using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ZecClient;

sealed record Asset(string Name, string Symbol, string Id, int Decimals, string Example)
{
    // Documented public test vectors and token IDs, never destinations for a transfer.
    const string SampleUA = "u1ddnjsdcpm36r6aq79n3s68shjweksnmwtdltrh046s8m6xcws9ygyawalxx8n6hg6vegk0wh8zjnafxgh6msppjsljvyt0ynece3lvm0";
    const string SampleSol = "So11111111111111111111111111111111111111112";
    internal static readonly Asset Native = new("ZEC  /  Zcash", "ZEC", "nep141:zec.omft.near", 8, SampleUA);
    // Only build the directory when the route picker is first needed.
    static readonly Lazy<Asset[]> Directory = new(ReadAssets);
    internal static Asset[] Others => Directory.Value;
    internal bool IsBridge => Symbol=="ZEC" && Id!=Native.Id;
    internal bool CanPreview => Example.Length>0;

    static Asset[] ReadAssets()
    {
        using var stream=typeof(Asset).Assembly.GetManifestResourceStream("RouteAssets.json")!;
        using var doc=JsonDocument.Parse(stream);
        return doc.RootElement.EnumerateArray().Select(row=>{
            string chain=row[0].GetString()!, symbol=row[1].GetString()!;
            string label=symbol=="ZEC"?"Bridged ZEC":symbol;
            return new Asset(label+"  /  "+Network(chain),symbol,row[3].GetString()!,
                row[2].GetInt32(),ExampleFor(chain));
        }).ToArray();
    }

    static string Network(string chain)=>chain switch {
        "abs"=>"Abstract","adi"=>"ADI","aleo"=>"Aleo","aptos"=>"Aptos","arb"=>"Arbitrum",
        "avax"=>"Avalanche","base"=>"Base","bch"=>"Bitcoin Cash","bera"=>"Berachain",
        "bsc"=>"BNB Chain","btc"=>"Bitcoin","cardano"=>"Cardano","dash"=>"Dash","doge"=>"Dogecoin",
        "eth"=>"Ethereum","fogo"=>"Fogo","gnosis"=>"Gnosis","hood"=>"Robinhood Chain",
        "hypercore"=>"HyperCore","ltc"=>"Litecoin","miden"=>"Miden","monad"=>"Monad","movement"=>"Movement",
        "near"=>"NEAR","op"=>"Optimism","plasma"=>"Plasma","pol"=>"Polygon","prl"=>"PRL","qtc"=>"Quantus",
        "scroll"=>"Scroll","sol"=>"Solana","starknet"=>"Starknet","stellar"=>"Stellar","sui"=>"Sui",
        "ton"=>"TON","tron"=>"TRON","xlayer"=>"X Layer","xrp"=>"XRP Ledger",_=>throw new InvalidDataException()
    };

    // Public protocol examples for dry requests only. Never substitute user addresses.
    static string ExampleFor(string chain)=>chain switch {
        "sol" or "fogo"=>SampleSol,
        "btc"=>"1BitcoinEaterAddressDontSendf59kuE",
        "near"=>"wrap.near",
        "starknet"=>"0x049d36570d4e46f48e99674bd3fcc84644ddd6b96f7c741b1562b82f9e004dc7",
        "abs" or "adi" or "arb" or "avax" or "base" or "bera" or "bsc" or "eth" or "gnosis" or
        "hood" or "hypercore" or "monad" or "op" or "plasma" or "pol" or "scroll" or "xlayer"
            =>"0xC02aaA39b223FE8D0A0e5C4F27eAD9083C756Cc2",
        "aptos" or "movement" or "sui"=>"0x334f8a73c50a796093399e6a7136092a9cab920b6c8096c13836666cd1a6b7dc",
        "bch"=>"bitcoincash:qpm2qsznhks23z7629mms6s4cwef74vcwvy22gdx6a",
        "aleo"=>"aleo1kelm7k8786anyygg788ntlgkx4uqkmkpj7k5ugfuqchd8rnf858sun3qcr",
        "cardano"=>"addr1v8wfpcg4qfhmnzprzysj6j9c53u5j56j8rvhyjp08s53s6g07rfjm",
        "doge"=>"D9nssC5jR1viPZhWwFvDkjYpJZYJVydN8k",
        "stellar"=>"GBD7QFQVR4QWNEJSHP4VN7RAAUKXTMZ4EJ4EBMCR7CP3HMF7RXEASTD7",
        "ton"=>"EQAWzEKcdnykvXfUNouqdS62tvrp32bCxuKS6eQrS6ISgcLo",
        "tron"=>"TQ1shhBFTN2TwaRXyH1oLyCz3Yvfbzgmbk",
        "xrp"=>"rDsbeomae4FXwgQTJp9Rs64Qg9vDiTCdBv",
        _=>""
    };
    public override string ToString()=>Name;

    internal string Units(string text)
    {
        var fields=text.Split('.');
        if (text.Length>35 || fields.Length>2 || fields.Any(s=>s.Length==0 || !s.All(char.IsAsciiDigit))
            || fields[0].Length>10 || fields.Length==2 && fields[1].Length>Decimals)
            throw new FormatException();
        var digits=(fields[0]+(fields.Length==2?fields[1]:"").PadRight(Decimals,'0')).TrimStart('0');
        if (digits.Length==0 || (this==Native && ulong.Parse(digits,CultureInfo.InvariantCulture)>2100000000000000))
            throw new FormatException();
        return digits;
    }

    internal string Display(string digits)
    {
        if (digits.Length is <1 or >38 || !digits.All(char.IsAsciiDigit) || digits[0]=='0')
            throw new InvalidDataException();
        if (this==Native && (digits.Length>16 || ulong.Parse(digits,CultureInfo.InvariantCulture)>2100000000000000)) throw new InvalidDataException();
        var padded=digits.PadLeft(Decimals+1,'0');
        return padded.Insert(padded.Length-Decimals,".").TrimEnd('0').TrimEnd('.')+" "+Symbol;
    }
}

sealed record Route(Asset From, Asset To, string Amount, DateTimeOffset Deadline)
{
    internal static Route Create(int index,bool inbound,string input,DateTimeOffset now)
    {
        var other=Asset.Others[index];
        if (!other.CanPreview) throw new InvalidDataException();
        var source=inbound?other:Asset.Native;
        return new Route(source,inbound?Asset.Native:other,source.Units(input),
            DateTimeOffset.FromUnixTimeSeconds(now.ToUnixTimeSeconds()+900));
    }
    internal object Body()=>new {
        dry=true, swapType="EXACT_INPUT", slippageTolerance=100, originAsset=From.Id, destinationAsset=To.Id,
        amount=Amount, refundTo=From.Example, recipient=To.Example, refundType="ORIGIN_CHAIN",
        depositType="ORIGIN_CHAIN", recipientType="DESTINATION_CHAIN",
        deadline=Deadline.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'",CultureInfo.InvariantCulture)
    };

    internal async Task<Estimate> Validate(JsonElement response,DateTimeOffset now,CancellationToken token)
    {
        var fields=await Inspector.Ask(new {op="verify",response},token);
        var expected=JsonSerializer.SerializeToElement(Body());
        foreach(var row in expected.EnumerateObject())
            if(!JsonElement.DeepEquals(row.Value,fields.GetProperty(row.Name))) throw new InvalidDataException();
        var time=fields.GetProperty("timestamp").GetDateTimeOffset();
        string Read(string key)=>fields.GetProperty(key).GetString()!;
        if (time<now.AddMinutes(-2) || time>now.AddSeconds(30) || Deadline<=now ||
            Read("amountIn")!=Amount || Read("minAmountIn")!=Amount) throw new InvalidDataException();
        var expectedOut=To.Display(Read("amountOut"));
        var minOut=To.Display(Read("minAmountOut"));
        var amount=BigInteger.Parse(Read("amountOut"), CultureInfo.InvariantCulture);
        var min=BigInteger.Parse(Read("minAmountOut"), CultureInfo.InvariantCulture);
        if (min>amount || min<amount*99/100) throw new InvalidDataException();
        return new Estimate(expectedOut,minOut,time);
    }
}
record Estimate(string Output, string Minimum, DateTimeOffset Time);

static class Inspector
{
    // A one-shot executable with no wallet or signing dependency. Arguments never contain input data.
    internal static async Task<JsonElement> Ask(object request, CancellationToken token)
    {
        var info=new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"zec-inspect.exe")) {
            UseShellExecute=false, RedirectStandardInput=true, RedirectStandardOutput=true,
            CreateNoWindow=true, WorkingDirectory=AppContext.BaseDirectory
        };
        info.Environment.Clear();
        info.Environment["SystemRoot"]=Environment.GetEnvironmentVariable("SystemRoot")!;
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(5));
        using var child=Process.Start(info) ?? throw new IOException();
        try
        {
            var input=JsonSerializer.SerializeToUtf8Bytes(request);
            if(input.Length>32768) throw new InvalidDataException();
            await child.StandardInput.BaseStream.WriteAsync(input,limit.Token);
            child.StandardInput.Close();
            var reply=await child.StandardOutput.ReadLineAsync(limit.Token);
            await child.WaitForExitAsync(limit.Token);
            if(child.ExitCode!=0 || reply is null || reply.Length>65536) throw new InvalidDataException();
            using var doc=JsonDocument.Parse(reply);
            if(doc.RootElement.TryGetProperty("error",out _)) throw new InvalidDataException();
            return doc.RootElement.Clone();
        }
        finally { if(!child.HasExited) child.Kill(); }
    }
}
