using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ZecClient;

sealed record Pool(string Address,string Base,string Quote,string Label,decimal Volume,decimal Liquidity,Asset? Paired,string Venue = "")
{
    internal bool SupportsCurve => Quote == PublicData.SolZec &&
        (Venue is "pump-fun" or "pumpswap") && Paired?.Decimals == 6;
    public string VolumeUsd => FormattableString.Invariant($"${Volume:N0}");
    public string LiquidityUsd => FormattableString.Invariant($"${Liquidity:N0}");
    public override string ToString() => FormattableString.Invariant(
        $"{Label}, 24 hour volume {Volume:N0} USD, liquidity {Liquidity:N0} USD");
}

sealed record Perpetual(decimal Mark,decimal Oracle,decimal Funding,decimal Interest);
sealed record Tape(decimal[] Closes,string[] Trades);

sealed partial class PublicData
{
    internal const string SolZec="A7bdiYdS5GjqGFtxf17ppRHtDKPkkRqbKtR27dxvQXaS";
    internal const string Perps="https://api.hyperliquid.xyz/info";
    internal const string Pools="https://api.geckoterminal.com/api/v2/networks/solana/";
    internal const string Pairs=Pools+"tokens/"+SolZec+"/pools?include=base_token,quote_token,dex&page=";

    static string Key58(string value)
    {
        const string alphabet="123456789ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz";
        if(value.Length is <32 or >44 || !value.All(alphabet.Contains)) throw new InvalidDataException();
        return value;
    }

    static decimal Metric(JsonElement field,bool signed=false)
    {
        if(!decimal.TryParse(field.ToString(),NumberStyles.Float,Inv,out var n) ||
            n>1e18m || n<(signed?-1m:0m)) throw new InvalidDataException();
        return n;
    }

    internal async Task<Perpetual> ReadPerp(CancellationToken token)
    {
        var reply=await Fetch(Perps,new{type="metaAndAssetCtxs"},token).ConfigureAwait(false);
        var assets=reply[0].GetProperty("universe");
        if(reply.GetArrayLength()!=2 || assets.GetArrayLength()!=reply[1].GetArrayLength() ||
            assets.GetArrayLength()>2048) throw new InvalidDataException();
        var index=Enumerable.Range(0,assets.GetArrayLength()).Single(i=>assets[i].GetProperty("name").GetString()=="ZEC");
        if(assets[index].TryGetProperty("isDelisted",out var gone) && gone.GetBoolean()) throw new InvalidDataException();
        var z=reply[1][index];
        var p=new Perpetual(Metric(z.GetProperty("markPx")),Metric(z.GetProperty("oraclePx")),
            Metric(z.GetProperty("funding"),true),Metric(z.GetProperty("openInterest")));
        if(p.Mark==0 || p.Oracle==0 || p.Funding>1) throw new InvalidDataException();
        return p;
    }

    internal async Task<Pool[]> ReadPools(int page,CancellationToken token)
    {
        if(page is <1 or >10) throw new ArgumentOutOfRangeException(nameof(page));
        var response=await Fetch(Pairs+page.ToString(Inv),null,token).ConfigureAwait(false);
        var items=response.GetProperty("data");
        if(items.GetArrayLength()>20) throw new InvalidDataException();
        if(items.GetArrayLength()==0) return [];
        var tokens=response.GetProperty("included").EnumerateArray()
            .Where(t=>t.GetProperty("type").GetString()=="token")
            .ToDictionary(t=>t.GetProperty("id").GetString()!,t=>t.GetProperty("attributes"));
        var result=new List<Pool>();
        foreach(var item in items.EnumerateArray())
        {
            try
            {
                var attrs=item.GetProperty("attributes");
                string Id(string rel)=>item.GetProperty("relationships").GetProperty(rel)
                    .GetProperty("data").GetProperty("id").GetString()!;
                string Mint(string rel)
                {
                    var id=Id(rel);
                    var address=Key58(tokens[id].GetProperty("address").GetString()!);
                    if(id!="solana_"+address) throw new InvalidDataException();
                    return address;
                }
                string Label(string mint)
                {
                    var known=Settlement.SingleOrDefault(token=>token.Id==mint);
                    if(known!=null) return known.Symbol;
                    var ticker=tokens["solana_"+mint].GetProperty("symbol").GetString();
                    if(string.IsNullOrEmpty(ticker) || ticker.Length>10 || Settlement.Any(token=>token.Symbol.Equals(ticker,StringComparison.OrdinalIgnoreCase))
                        || !ticker.All(c=>char.IsAsciiLetterOrDigit(c)||c is '$' or '.' or '-')) return mint[..6]+"…";
                    return ticker;
                }
                var address=Key58(attrs.GetProperty("address").GetString()!);
                var a=Mint("base_token");
                var b=Mint("quote_token");
                var dex=Id("dex");
                if((a==SolZec)==(b==SolZec) || item.GetProperty("id").GetString()!="solana_"+address ||
                    dex.Length is 0 or >32 || !dex.All(c=>char.IsAsciiLetterOrDigit(c)||c is '-' or '_')) continue;
                var other=a==SolZec?b:a;
                Asset? paired=Settlement.SingleOrDefault(t=>t.Id==other);
                if(paired==null && tokens["solana_"+other].TryGetProperty("decimals",out var scale) &&
                    scale.ValueKind==JsonValueKind.Number && scale.TryGetInt32(out int digits) && digits is >=0 and <=18)
                    paired=new Asset(Label(other),Label(other),other,digits,"");
                var venue=dex.Length>11?dex[..10]+"…":dex;
                result.Add(new Pool(address,a,b,$"{Label(a)}/{Label(b)}  {venue}",
                    Metric(attrs.GetProperty("volume_usd").GetProperty("h24")),Metric(attrs.GetProperty("reserve_in_usd")),paired,dex));
            }
            catch(Exception ex) when(ex is KeyNotFoundException or InvalidOperationException or InvalidDataException
                or ArgumentNullException) { continue; }
        }
        return result.DistinctBy(row=>row.Address).OrderByDescending(row=>row.Volume).ToArray();
    }

    internal async Task<Tape> ReadTape(Pool pool,CancellationToken token)
    {
        var path=Pools+"pools/"+Key58(pool.Address)+"/";
        var candles=Fetch(path+"ohlcv/hour?aggregate=1&limit=24&currency=usd&token=base",null,token);
        var trades=Fetch(path+"trades",null,token);
        await Task.WhenAll(candles,trades).ConfigureAwait(false);
        var bars=(await candles).GetProperty("data").GetProperty("attributes").GetProperty("ohlcv_list");
        if(bars.GetArrayLength() is <2 or >24) throw new InvalidDataException();
        var times=new SortedDictionary<long,decimal>();
        var now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach(var bar in bars.EnumerateArray())
        {
            var stamp=bar[0].GetInt64();
            var close=Metric(bar[4]);
            if(stamp>now+60 || close<=0 || !times.TryAdd(stamp,close)) throw new InvalidDataException();
        }
        if(times.Keys.Last()<now-7200) throw new InvalidDataException();
        var records=(await trades).GetProperty("data");
        if(records.GetArrayLength()>300) throw new InvalidDataException();
        var recent=new List<string>();
        foreach(var row in records.EnumerateArray())
        {
            var t=row.GetProperty("attributes");
            if(t.TryGetProperty("is_anomalous",out var odd) && odd.ValueKind==JsonValueKind.True) continue;
            string? S(string key)=>t.GetProperty(key).GetString();
            var a=S("from_token_address");
            var b=S("to_token_address");
            if(!((a==pool.Base && b==pool.Quote)||(a==pool.Quote && b==pool.Base))) continue;
            var date=t.GetProperty("block_timestamp").GetDateTimeOffset();
            if(date.ToUnixTimeSeconds()>now+60 || date.ToUnixTimeSeconds()<now-86400) continue;
            var side=b==pool.Base?"BUY ":"SELL";
            var usd=Metric(t.GetProperty("volume_in_usd"));
            recent.Add(FormattableString.Invariant($"{date.UtcDateTime:HH:mm:ss}    {side}    ${usd,12:N2}"));
            if(recent.Count==5) break;
        }
        return new Tape(times.Values.ToArray(),recent.ToArray());
    }
}
