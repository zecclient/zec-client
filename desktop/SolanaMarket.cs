using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ZecClient;

sealed record MintSupply(ulong Units, int Decimals, ulong Slot);
sealed record PoolQuote(string Estimate, string Minimum, int FeeBps, string Sources, DateTime Retrieved);

sealed partial class PublicData
{
    internal const string SolanaRpc = "https://api.mainnet-beta.solana.com/";
    internal const string Jupiter = "https://api.jup.ag/swap/v2/order?";
    internal const string SolMint = "So11111111111111111111111111111111111111112";
    internal const string UsdcMint = "EPjFWdd5AufqSSqeM2qN1xzybapC8G4wEGGkZwyTDt1v";

    internal static readonly Asset[] Settlement =
    [
        new("ZEC", "ZEC", SolZec, 8, ""),
        new("SOL", "SOL", SolMint, 9, ""),
        new("USDC", "USDC", UsdcMint, 6, "")
    ];

    static ulong RawUnits(string? text)
    {
        if (!ulong.TryParse(text, NumberStyles.None, Inv, out var value) || text != value.ToString(Inv))
            throw new InvalidDataException();
        return value;
    }

    internal async Task<MintSupply> ReadSupply(string mint, CancellationToken token)
    {
        var response = await Fetch(SolanaRpc, new {
            jsonrpc = "2.0", id = 1, method = "getTokenSupply",
            @params = new object[] { Key58(mint), new { commitment = "finalized" } }
        }, token).ConfigureAwait(false);
        if (response.GetProperty("jsonrpc").GetString() != "2.0" || response.GetProperty("id").GetInt32() != 1 ||
            response.TryGetProperty("error", out _)) throw new InvalidDataException();
        var result = response.GetProperty("result");
        var value = result.GetProperty("value");
        ulong slot = result.GetProperty("context").GetProperty("slot").GetUInt64();
        ulong raw = RawUnits(value.GetProperty("amount").GetString());
        int decimals = value.GetProperty("decimals").GetInt32();
        if (slot == 0 || decimals is < 0 or > 18 || mint == SolZec && (decimals != 8 || raw > 2100000000000000))
            throw new InvalidDataException();
        return new MintSupply(raw, decimals, slot);
    }

    internal async Task<PoolQuote> QuotePool(Asset input, Asset output, string amount, CancellationToken token)
    {
        var units = input.Units(amount);
        if (input.Id == output.Id || RawUnits(units) == 0) throw new FormatException();
        foreach (var asset in new[] { input, output })
        {
            var known = Settlement.SingleOrDefault(a => a.Id == asset.Id);
            if (known != null)
            {
                if (known.Decimals != asset.Decimals || known.Symbol != asset.Symbol) throw new InvalidDataException();
                continue;
            }
            var supply = await ReadSupply(asset.Id, token).ConfigureAwait(false);
            if (supply.Units == 0 || supply.Decimals != asset.Decimals) throw new InvalidDataException();
        }
        token.ThrowIfCancellationRequested();
        var url = Jupiter + "inputMint=" + Key58(input.Id) + "&outputMint=" + Key58(output.Id) +
            "&amount=" + units + "&slippageBps=100";
        var reply = await Fetch(url, null, token).ConfigureAwait(false);
        return ReadQuote(reply, input, output, units);
    }

    internal static PoolQuote ReadQuote(JsonElement reply, Asset input, Asset output, string units)
    {
        string? Field(string name) => reply.GetProperty(name).GetString();
        bool Present(string name) => reply.TryGetProperty(name, out var value) && !string.IsNullOrEmpty(value.GetString());
        if (Present("transaction") || Present("taker") || reply.TryGetProperty("errorCode", out _) ||
            Field("inputMint") != input.Id || Field("outputMint") != output.Id || Field("swapMode") != "ExactIn" ||
            Field("inAmount") != units || reply.GetProperty("slippageBps").GetInt32() != 100)
            throw new InvalidDataException();
        var raw = RawUnits(Field("outAmount"));
        var floor = RawUnits(Field("otherAmountThreshold"));
        var fee = reply.GetProperty("feeBps").GetInt32();
        if (floor == 0 || floor > raw || floor < decimal.Floor(.99m * raw) || fee is < 0 or > 10000)
            throw new InvalidDataException();
        var plan = reply.GetProperty("routePlan");
        if (plan.GetArrayLength() is 0 or > 64) throw new InvalidDataException();
        var swaps = plan.EnumerateArray().Select(row => row.GetProperty("swapInfo")).ToArray();
        if (!swaps.Any(s => s.GetProperty("inputMint").GetString() == input.Id) ||
            !swaps.Any(s => s.GetProperty("outputMint").GetString() == output.Id))
            throw new InvalidDataException();
        static string Name(JsonElement swap)
        {
            var text = swap.GetProperty("label").GetString();
            return text is { Length: > 0 and <= 32 } && text.All(c => char.IsAsciiLetterOrDigit(c) || " .-_()/".Contains(c))
                ? text : "Liquidity source";
        }
        return new(output.Display(raw.ToString(Inv)), output.Display(floor.ToString(Inv)), fee,
            string.Join(" + ", swaps.Select(Name).Distinct()), DateTime.UtcNow);
    }
}
