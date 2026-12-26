using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ZecClient;

// The signer never calls this client. Only the terminal has network controls.
// Every action specifies an exact destination. No redirects, proxies or cookies.
sealed partial class PublicData : IDisposable
{
    readonly HttpClient client;
    const string Remote = "https://api.zecblock.com/v1/";
    const string Exchange = "https://api.exchange.coinbase.com/products/ZEC-USD/";
    internal const string Near = "https://1click.chaindefuser.com/v0/quote";
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    internal PublicData(HttpMessageHandler? test = null)
    {
        client = new HttpClient(test ?? new SocketsHttpHandler {
            AllowAutoRedirect = false, UseCookies = false, UseProxy = false,
            ConnectTimeout = TimeSpan.FromSeconds(5), MaxConnectionsPerServer = 2,
            MaxResponseHeadersLength = 32, MaxResponseDrainSize = 0,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        }) { Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 1024 * 1024 };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ZecClient/0.1");
    }

    public void Dispose() => client.Dispose();

    async Task<JsonElement> Fetch(string url, object? payload, CancellationToken token,
        string jwt = "", string auth = "")
    {
        using var message = new HttpRequestMessage(payload == null ? HttpMethod.Get : HttpMethod.Post, url);
        if (payload != null)
            message.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        if (jwt.Length > 0)
        {
            if (url != Near || jwt.Length > 4096 || !jwt.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_'))
                throw new InvalidDataException();
            message.Headers.Add("X-API-Key", jwt);
        }
        if (auth.Length > 0)
        {
            if (message.RequestUri!.Host != "127.0.0.1" || auth.Length > 512 || !auth.Contains(':'))
                throw new InvalidDataException();
            message.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(auth)));
        }
        using var response = await client.SendAsync(message, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var bytes = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
        if (url == Near && bytes.Length > 30000) throw new InvalidDataException();
        using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 18, AllowDuplicateProperties = false });
        return doc.RootElement.Clone();
    }

    internal Task<JsonElement> Preview(Route request, string jwt, CancellationToken token)
        => Fetch(Near, request.Body(), token, jwt);

    static long Number(JsonElement value) => long.Parse(value.ToString(), NumberStyles.None, Inv);
    static string Hash(JsonElement value)
    {
        var h = value.GetString()!;
        if (h.Length != 64 || !h.All(char.IsAsciiHexDigit) || h.All(c => c == '0')) throw new InvalidDataException();
        return h.ToLowerInvariant();
    }

    internal static Snapshot ParseTip(JsonElement root, string source)
    {
        var height = Number(root.GetProperty("blocks"));
        var supply = Number(root.GetProperty("chainSupply").GetProperty("chainValueZat"));
        var branch = root.GetProperty("consensus").GetProperty("chaintip").GetString();
        if (root.GetProperty("chain").GetString() != "main" || height is < 1 or > int.MaxValue ||
            supply is <= 0 or > 2100000000000000 || branch is not { Length: 8 } || !branch.All(char.IsAsciiHexDigit))
            throw new InvalidDataException();
        var pools = new Dictionary<string, long>();
        foreach (var row in root.GetProperty("valuePools").EnumerateArray())
        {
            var name = row.GetProperty("id").GetString()!;
            if (name is not ("transparent" or "sprout" or "sapling" or "orchard" or "ironwood" or "lockbox" or "fdldf" or "pqtransparent")
                || !pools.TryAdd(name, Number(row.GetProperty("chainValueZat")))) throw new InvalidDataException();
        }
        if (!pools.ContainsKey("transparent") || pools.Values.Sum()!=supply) throw new InvalidDataException();
        return new Snapshot(source, height, Hash(root.GetProperty("bestblockhash")), branch,
            supply, pools, DateTimeOffset.UtcNow);
    }

    static string Loopback(int port) => port is >= 1024 and <= 65535
        ? $"http://127.0.0.1:{port}/" : throw new InvalidDataException();

    async Task<JsonElement> Rpc(int port, string auth, string method, object[] args, CancellationToken token)
    {
        var result = await Fetch(Loopback(port), new { jsonrpc = "2.0", id = 1, method, @params = args }, token, auth: auth);
        if (result.GetProperty("id").GetInt32()!=1 ||
            result.TryGetProperty("error", out var e) && e.ValueKind != JsonValueKind.Null) throw new InvalidDataException();
        return result.GetProperty("result");
    }

    internal async Task<Snapshot> ReadTip(bool remote, int port, string auth, Snapshot? saved, CancellationToken token)
    {
        var obj = remote ? (await Fetch(Remote+"network/blockchain-info", null, token)).GetProperty("data")
                         : await Rpc(port, auth, "getblockchaininfo", Array.Empty<object>(), token);
        var tip = ParseTip(obj, remote ? "ZecBlock" : $"127.0.0.1:{port}");
        if (saved == null) return tip;
        if (tip.Height < saved.Height) throw new InvalidDataException();
        var hash = saved.Height == tip.Height ? tip.Hash : remote
            ? (await Block(true, port, "", saved.Height, token)).Hash
            : Hash(await Rpc(port, auth, "getblockhash", new object[]{saved.Height}, token));
        if (hash != saved.Hash || (tip.Height == saved.Height && tip.Branch != saved.Branch))
            throw new InvalidDataException();
        return tip;
    }

    internal async Task<BlockInfo> Block(bool remote, int port, string auth, long height, CancellationToken token)
    {
        if (height is <=0 or > int.MaxValue) throw new InvalidDataException();
        var row = remote ? (await Fetch(Remote+"blocks/"+height.ToString(Inv), null, token)).GetProperty("data")
            : await Rpc(port, auth, "getblock", new object[]{height.ToString(Inv),1}, token);
        if (Number(row.GetProperty("height")) != height) throw new InvalidDataException();
        return new BlockInfo(height, Hash(row.GetProperty("hash")),
            Hash(row.GetProperty(remote ? "previous_block_hash" : "previousblockhash")),
            DateTimeOffset.FromUnixTimeSeconds(Number(row.GetProperty(remote ? "timestamp" : "time"))),
            remote ? Number(row.GetProperty("transaction_count")) : row.GetProperty("tx").GetArrayLength());
    }

    static decimal Price(JsonElement value)
    {
        var n = decimal.Parse(value.ToString(), NumberStyles.AllowDecimalPoint, Inv);
        return n is > 0 and < 1000000000 ? n : throw new InvalidDataException();
    }

    internal async Task<Market> ReadMarket(bool daily, CancellationToken token)
    {
        int step = daily ? 86400 : 3600;
        var ticks = Fetch(Exchange+"candles?granularity="+step, null, token);
        var stats = Fetch(Exchange+"stats", null, token);
        await Task.WhenAll(stats,ticks);
        var obj = await stats;
        var history = await ticks;
        if (history.GetArrayLength() > 512) throw new InvalidDataException();
        var candles = history.EnumerateArray().Select(row =>
            new Candle(DateTimeOffset.FromUnixTimeSeconds(Number(row[0])), Price(row[4]))).OrderBy(c=>c.Time)
            .TakeLast(daily ? 30 : 24).ToArray();
        var now = DateTimeOffset.UtcNow;
        if (candles.Length != (daily ? 30 : 24) || candles[^1].Time > now.AddMinutes(1) ||
            candles[^1].Time < now.AddSeconds(-2*step) ||
            candles.Zip(candles.Skip(1)).Any(p=>(p.Second.Time-p.First.Time).TotalSeconds!=step))
            throw new InvalidDataException();
        var high=Price(obj.GetProperty("high"));
        var low=Price(obj.GetProperty("low"));
        var price=Price(obj.GetProperty("last"));
        if (low>price || price>high) throw new InvalidDataException();
        return new Market(price, Price(obj.GetProperty("open")), high, low, Price(obj.GetProperty("volume")),
            candles, now);
    }
}

record Snapshot(string Source, long Height, string Hash, string Branch, long Supply,
    Dictionary<string,long> Pools, DateTimeOffset At)
{
    public long Shielded => Pools.Where(k=>k.Key is "orchard" or "sapling" or "ironwood" or "sprout").Sum(k=>k.Value);
}
record BlockInfo(long Height, string Hash, string Previous, DateTimeOffset Time, long Transactions);
record Candle(DateTimeOffset Time, decimal Close);
record Market(decimal Price, decimal Open, decimal High, decimal Low, decimal Volume, Candle[] Candles, DateTimeOffset At);
