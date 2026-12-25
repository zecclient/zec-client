using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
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
    internal static readonly Asset[] Others = {
        new("SOL  /  Solana","SOL","nep141:sol.omft.near",9,SampleSol),
        new("USDC  /  Solana","USDC","nep141:sol-5ce3bf3a31af18be40ba30f721101b4341690186.omft.near",6,SampleSol),
        new("BTC  /  Bitcoin","BTC","nep141:btc.omft.near",8,"1BitcoinEaterAddressDontSendf59kuE"),
        new("ETH  /  Ethereum","ETH","nep141:eth.omft.near",18,"0xC02aaA39b223FE8D0A0e5C4F27eAD9083C756Cc2"),
        new("Bridged ZEC  /  Solana","ZEC","1cs_v1:sol:spl:A7bdiYdS5GjqGFtxf17ppRHtDKPkkRqbKtR27dxvQXaS",8,SampleSol),
        new("Bridged ZEC  /  NEAR","ZEC","1cs_v1:near:nep141:zec.omft.near",8,"wrap.near"),
        new("Bridged ZEC  /  Starknet","ZEC","1cs_v1:starknet:erc20:0x05ce53b9b68fb8e9ecab9283a96d97948914733fd6ed8d9a53a276a419497841",8,
            "0x049d36570d4e46f48e99674bd3fcc84644ddd6b96f7c741b1562b82f9e004dc7")
    };
    public override string ToString()=>Name;

    internal string Units(string text)
    {
        var fields=text.Split('.');
        if (text.Length>30 || fields.Length>2 || fields.Any(s=>s.Length==0 || !s.All(char.IsAsciiDigit))
            || fields[0].Length>10 || fields.Length==2 && fields[1].Length>Decimals)
            throw new FormatException();
        var digits=(fields[0]+(fields.Length==2?fields[1]:"").PadRight(Decimals,'0')).TrimStart('0');
        if (digits.Length==0 || (this==Native && ulong.Parse(digits,CultureInfo.InvariantCulture)>2100000000000000))
            throw new FormatException();
        return digits;
    }

    internal string Display(string digits)
    {
        if (digits.Length is <1 or >28 || !digits.All(char.IsAsciiDigit) || digits[0]=='0')
            throw new InvalidDataException();
        var padded=digits.PadLeft(Decimals+1,'0');
        return padded.Insert(padded.Length-Decimals,".").TrimEnd('0').TrimEnd('.')+" "+Symbol;
    }
}

sealed record Route(Asset From, Asset To, string Amount, DateTimeOffset Deadline)
{
    internal static Route Create(int index,bool inbound,string input,DateTimeOffset now)
    {
        var other=Asset.Others[index];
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
        decimal amount=decimal.Parse(Read("amountOut"), CultureInfo.InvariantCulture);
        decimal min=decimal.Parse(Read("minAmountOut"), CultureInfo.InvariantCulture);
        if (min>amount || min<decimal.Floor(amount*0.99m)) throw new InvalidDataException();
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
