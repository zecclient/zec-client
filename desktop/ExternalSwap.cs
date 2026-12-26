using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ZecClient;

// A one-time, external-wallet route. The shielded wallet never signs this deposit.
sealed record ExternalSwap(Route Route, string Refund, string Recipient)
{
    const string BridgedMint = PublicData.SolZec;
    const string UsdcMint = "EPjFWdd5AufqSSqeM2qN1xzybapC8G4wEGGkZwyTDt1v";

    internal static bool Supported(Asset asset) => (asset.Id, asset.Symbol, asset.Decimals) is
        ("nep141:sol.omft.near", "SOL", 9) or
        ("nep141:sol-5ce3bf3a31af18be40ba30f721101b4341690186.omft.near", "USDC", 6) or
        ("1cs_v1:sol:spl:" + BridgedMint, "ZEC", 8);

    internal static string Mint(Asset other) => other.Symbol switch
    {
        "ZEC" => BridgedMint,
        "USDC" => UsdcMint,
        _ => ""
    };

    internal static string Chain(Asset asset) => asset == Asset.Native ? "Zcash" : "Solana";

    static async Task ValidateAddress(Asset asset, string address, CancellationToken token)
    {
        if (address.Length is < 20 or > 64 || address == asset.Example ||
            address is BridgedMint or UsdcMint) throw new InvalidDataException();
        string network = asset == Asset.Native ? "zcash" :
            Supported(asset) ? "solana" : throw new InvalidDataException();
        var result = await Inspector.Ask(new { op = "external", network, address }, token);
        if (result.GetProperty("network").GetString() != network) throw new InvalidDataException();
    }

    internal async Task ValidateInputs(CancellationToken token)
    {
        if ((Route.From == Asset.Native) == (Route.To == Asset.Native) || Refund == Recipient)
            throw new InvalidDataException();
        await Task.WhenAll(ValidateAddress(Route.From, Refund, token), ValidateAddress(Route.To, Recipient, token));
    }

    internal object Body() => Route.Terms(false, Refund, Recipient);

    internal async Task<DepositTerms> Verify(JsonElement response, CancellationToken token)
    {
        var fields = await Inspector.Ask(new { op = "order", response }, token);
        return await ReadSignedFields(fields, DateTimeOffset.UtcNow, token);
    }

    internal async Task<DepositTerms> ReadSignedFields(JsonElement fields, DateTimeOffset now, CancellationToken token)
    {
        var estimate = Route.ReadTerms(fields, Body(), now);
        string deposit = fields.GetProperty("depositAddress").GetString()!;
        if (deposit == Refund || deposit == Recipient || Route.Deadline <= now.AddMinutes(5))
            throw new InvalidDataException();
        string Fee(string key, Asset asset)
        {
            if (!fields.TryGetProperty(key, out var fee)) return "Not quoted";
            string units = fee.GetString()!;
            return units == "0" ? "0 " + asset.Symbol : asset.Display(units);
        }
        string withdrawal = Fee("withdrawFee", Route.To);
        string refund = Fee("refundFee", Route.From);
        await ValidateAddress(Route.From, deposit, token);
        return new DepositTerms(this, estimate, deposit, withdrawal, refund);
    }
}

sealed record DepositTerms(ExternalSwap Swap, Estimate Estimate, string Deposit, string WithdrawalFee, string RefundFee)
{
    // Stop showing payment instructions early to allow time for confirmation.
    internal DateTimeOffset SendBy => Swap.Route.Deadline.AddMinutes(-5);
    internal bool Active(DateTimeOffset now) => now >= Estimate.Time.AddSeconds(-30) && now < SendBy;

    internal async Task CheckReceipt(JsonElement response, CancellationToken token)
    {
        // A past deposit can still be tracked. Check its original terms at issuance,
        // without reopening the payment window.
        var signed = await Inspector.Ask(new { op = "order", response }, token);
        var original = await Swap.ReadSignedFields(signed, Estimate.Time, token);
        if (original != this) throw new InvalidDataException();
    }
}

sealed partial class PublicData
{
    internal async Task<DepositTerms?> RequestOrder(ExternalSwap swap, string key, CancellationToken token)
    {
        try { await swap.ValidateInputs(token); }
        catch (InvalidDataException) { return null; }
        token.ThrowIfCancellationRequested();
        var response = await Fetch(Near, swap.Body(), token, key);
        token.ThrowIfCancellationRequested();
        return await swap.Verify(response, token);
    }
}
