using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ZecClient;

sealed record PumpCurve(Asset Coin, string Address, ulong VirtualTokens, ulong VirtualQuote,
    ulong Tokens, ulong Quote, ulong InitialSupply, bool Complete)
{
    public string Ticker => Coin.Symbol;
    public string ShortMint => Coin.Id[..5] + "…" + Coin.Id[^5..];
    public string State => Complete ? "Complete" : "Open";
    public string Reserves => (Quote / 100000000m).ToString("0.########", CultureInfo.InvariantCulture);
    public override string ToString() => $"{Ticker}, {ShortMint}, {State}, {Reserves} bridged ZEC in reserve";

    // Isolate the change in reserves. Execution can include fees, taxes and migration.
    internal (ulong Output, decimal Impact) Depth(ulong input, bool buy)
    {
        if (Complete || input == 0) throw new InvalidOperationException();
        ulong x = buy ? VirtualQuote : VirtualTokens;
        ulong y = buy ? VirtualTokens : VirtualQuote;
        BigInteger denominator = (BigInteger)x + input;
        BigInteger ideal = (BigInteger)y * input;
        ulong output = (ulong)(ideal / denominator);
        if (output == 0 || output >= (buy ? Tokens : Quote) || denominator > ulong.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(input));
        // Include rounding to whole base units in the difference from spot.
        BigInteger loss = ideal - (BigInteger)x * output;
        return (output, (decimal)(loss * 100000000 / ideal) / 1000000m);
    }
}

sealed record CurveBook(PumpCurve[] Items, int Page, ulong Slot, DateTime At, Pool[][] Sources);

sealed partial class PublicData
{
    const string TokenProgram = "TokenkegQfeZyiNwAJbNbGKPFXCWuBvf9Ss623VQ5DA";
    const string Token2022 = "TokenzQdBNbLqP5VEhdkAS6EPFLC1PHnBqCXEpPxuEb";
    // Base58-decoded SolZec mint. The quote mint in the Pump account is binary.
    static readonly byte[] QuoteKey = Convert.FromHexString("8769d3af5983df446c4ebf258400afda125d71c13f12c6147cfbca313c9ef213");

    internal async Task<CurveBook> ReadCurves(int page, string mint, CancellationToken token)
    {
        Asset[] coins;
        Pool[][] pages = [];
        var expected = new Dictionary<string, string>();
        if (page == 0)
        {
            if (Key58(mint) == SolZec) throw new FormatException();
            coins = [new Asset("Token", "Token", mint, 6, "")];
        }
        else
        {
            if (page is < 1 or > 5 || mint.Length != 0) throw new ArgumentOutOfRangeException(nameof(page));
            pages = await Task.WhenAll(ReadPools(page * 2 - 1, token), ReadPools(page * 2, token)).ConfigureAwait(false);
            var candidates = pages.SelectMany(a => a).Where(p => p.SupportsCurve).ToArray();
            foreach (var p in candidates.Where(p => p.Venue == "pump-fun")) expected.TryAdd(p.Base, p.Address);
            coins = candidates.Select(p => p.Paired!).DistinctBy(a => a.Id).ToArray();
        }
        if (coins.Length == 0) return new([], page, 0, DateTime.UtcNow, pages);

        // One local derivation and a single finalized bank read for up to 40 pairs.
        var ids = coins.Select(a => a.Id).ToArray();
        var found = await Inspector.Ask(new { op = "pump", mints = ids }, token).ConfigureAwait(false);
        var program = found.GetProperty("program").GetString()!;
        var curves = found.GetProperty("curves").EnumerateArray().Select(k => k.GetString()!).ToArray();
        if (curves.Length != coins.Length) throw new InvalidDataException();
        var keys = ids.Concat(curves).ToArray();
        var rpc = await Fetch(SolanaRpc, new {
            jsonrpc = "2.0", id = 1, method = "getMultipleAccounts",
            @params = new object[] { keys, new { commitment = "finalized", encoding = "base64",
                dataSlice = new { offset = 0, length = 166 } } }
        }, token).ConfigureAwait(false);
        if (rpc.GetProperty("id").GetInt32() != 1 || rpc.GetProperty("jsonrpc").GetString() != "2.0" ||
            rpc.TryGetProperty("error", out _)) throw new InvalidDataException();
        var result = rpc.GetProperty("result");
        ulong slot = result.GetProperty("context").GetProperty("slot").GetUInt64();
        var accounts = result.GetProperty("value");
        if (slot == 0 || accounts.GetArrayLength() != keys.Length) throw new InvalidDataException();

        var decoded = new List<PumpCurve>();
        for (int i = 0; i < coins.Length; i++)
        {
            if (expected.TryGetValue(ids[i], out var expectedCurve) && expectedCurve != curves[i]) continue;
            var curve = accounts[i + coins.Length];
            if (curve.ValueKind == JsonValueKind.Null || accounts[i].ValueKind == JsonValueKind.Null) continue;
            var row = DecodeCurve(coins[i], curves[i], accounts[i], curve, program);
            if (row != null) decoded.Add(row);
        }
        return new(decoded.OrderBy(c => c.Complete).ThenByDescending(c => c.Quote).ToArray(), page, slot, DateTime.UtcNow, pages);
    }

    static byte[] Slice(JsonElement account)
    {
        var data = account.GetProperty("data");
        int space = account.GetProperty("space").GetInt32();
        if (space < 0 || account.GetProperty("executable").GetBoolean() || data.GetArrayLength() != 2 ||
            data[1].GetString() != "base64" || data[0].GetString() is not { Length: <= 224 } encoded)
            throw new InvalidDataException();
        var bytes = Convert.FromBase64String(encoded);
        if (bytes.Length != Math.Min(space, 166)) throw new InvalidDataException();
        return bytes;
    }

    static PumpCurve? DecodeCurve(Asset coin, string address, JsonElement mint, JsonElement account, string program)
    {
        if (account.GetProperty("owner").GetString() != program) return null;
        string? owner = mint.GetProperty("owner").GetString();
        if (owner is not (TokenProgram or Token2022)) return null;
        var token = Slice(mint);
        var raw = Slice(account);
        if (raw.Length < 115 || token.Length < 82 || token[44] != 6 || token[45] != 1 ||
            token.Length != 82 && (owner != Token2022 || token.Length != 166 || token[165] != 1)) return null;
        // Pump IDL: five u64s, complete, creator, two flags, then the quote mint.
        ReadOnlySpan<byte> discriminator = [23, 183, 248, 55, 96, 216, 172, 96];
        if (!raw.AsSpan(0,8).SequenceEqual(discriminator) || !raw.AsSpan(83,32).SequenceEqual(QuoteKey) ||
            raw[48] > 1 || raw[81] > 1 || raw[82] > 1) return null;
        ulong At(int offset) => BinaryPrimitives.ReadUInt64LittleEndian(raw.AsSpan(offset));
        ulong virtualTokens = At(8), virtualQuote = At(16), tokens = At(24), quote = At(32), total = At(40);
        ulong supply = BinaryPrimitives.ReadUInt64LittleEndian(token.AsSpan(36));
        bool complete = raw[48] == 1;
        if (total == 0 || supply == 0 || tokens > supply || tokens > total || quote > 2100000000000000 ||
            complete != (tokens == 0) || !complete && (virtualTokens <= tokens || virtualQuote <= quote))
            return null;
        return new(coin, address, virtualTokens, virtualQuote, tokens, quote, total, complete);
    }
}
