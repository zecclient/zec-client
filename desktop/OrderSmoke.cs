using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace ZecClient;

public partial class Terminal
{
    static async Task TestOrderTerms(string transparent, JsonElement preview)
    {
        static void Require(bool ok, string step)
        {
            if (!ok) throw new InvalidOperationException("Swap " + step);
        }

        static async Task Reject(Func<Task> check, string step)
        {
            try { await check(); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("Swap accepted " + step);
        }

        var now = DateTimeOffset.UtcNow;
        var token = CancellationToken.None;
        var sol = new string('1', 31) + "2";
        var other = new string('1', 31) + "3";
        var route = Route.Create(0, true, "0.1", now);
        var request = new ExternalSwap(route, sol, transparent);
        Require(Asset.Others.Count(ExternalSwap.Supported) == 3, "supported pairs");
        Require(!ExternalSwap.Supported(route.From with { Decimals = 8 }) &&
            !ExternalSwap.Supported(route.From with { Id = "other" }), "asset identity");
        await request.ValidateInputs(token);
        await new ExternalSwap(Route.Create(0, false, "0.1", now), transparent, sol).ValidateInputs(token);
        await Reject(() => (request with { Recipient = Asset.Native.Example }).ValidateInputs(token), "shielded handoff");
        await Reject(() => (request with { Refund = route.From.Example }).ValidateInputs(token), "sample refund");
        await Reject(() => (request with { Recipient = other }).ValidateInputs(token), "wrong receiver chain");
        await Reject(() => request.Verify(preview, token), "preview signature");

        // Check the desktop policy separately from the Rust provider-signature tests.
        var fields = JsonSerializer.SerializeToNode(request.Body())!.AsObject();
        Require(fields["dry"]!.GetValue<bool>() == false && fields["refundTo"]!.GetValue<string>() == sol &&
            fields["recipient"]!.GetValue<string>() == transparent, "explicit wallet addresses");
        fields["timestamp"] = now;
        fields["amountIn"] = route.Amount;
        fields["minAmountIn"] = route.Amount;
        fields["amountOut"] = "12500000";
        fields["minAmountOut"] = "12375000";
        fields["depositAddress"] = other;
        fields["withdrawFee"] = "250";
        fields["refundFee"] = "10000";
        Task<DepositTerms> Read() => request.ReadSignedFields(JsonSerializer.SerializeToElement(fields), now, token);
        var accepted = await Read();
        Require(accepted.Estimate.Minimum == "0.12375 ZEC" && accepted.WithdrawalFee == "0.0000025 ZEC" &&
            accepted.RefundFee == "0.00001 SOL" && accepted.Active(now) && !accepted.Active(accepted.SendBy),
            "exact units and deposit cutoff");

        async Task Change(string name, JsonNode value)
        {
            var prior = fields[name];
            fields[name] = value;
            await Reject(Read, name);
            fields[name] = prior;
        }
        await Change("recipient", sol);
        await Change("refundTo", other);
        await Change("depositAddress", sol);
        await Change("depositAddress", "not-an-address");
        await Change("dry", true);
        await Change("originAsset", "other");
        await Change("destinationAsset", "other");
        await Change("timestamp", now.AddMinutes(-3));
        await Change("deadline", now.AddMinutes(4));
        await Change("amountIn", "1");
        await Change("minAmountOut", "12374999");
        await Change("refundFee", "-1");
    }
}
