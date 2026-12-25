using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;

namespace ZecClient;

public partial class Terminal
{
    // Offline response harness. All requests fail unless matched here.
    sealed class Replay : HttpMessageHandler
    {
        internal readonly List<Uri> Seen = new();
        internal string Signed = File.ReadAllText("dry.json");
        internal bool LocalDown=true, Fork, WrongChain, Delayed;
        internal long Height=3711765;
        internal bool Bad;
        internal int WithKey;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            var u=request.RequestUri!;
            Seen.Add(u);
            bool local=u.Host=="127.0.0.1";
            if (request.Headers.Contains("X-API-Key"))
            {
                WithKey++;
                if (u.AbsoluteUri!=PublicData.Near || request.Headers.GetValues("X-API-Key").Single()!="test.only.key") Bad=true;
            }
            if (local!=(request.Headers.Authorization!=null)) Bad=true;
            if (Delayed) await Task.Delay(10000,token);
            if (local && LocalDown) throw new HttpRequestException();
            var body=request.Content==null ? "" : await request.Content.ReadAsStringAsync(token);
            if (u.AbsoluteUri==PublicData.Near)
            {
                using var doc=JsonDocument.Parse(body);
                if (doc.RootElement.GetProperty("dry").GetBoolean()!=true || request.Method!=HttpMethod.Post ||
                    body.Contains("test.only.key") || body.Contains("private-input")) Bad=true;
                return new HttpResponseMessage(HttpStatusCode.OK){ Content=new StringContent(Signed) };
            }
            string hash=new(Fork?'c':'a',64);
            object obj;
            if(local || u.AbsolutePath=="/v1/network/blockchain-info")
            {
                var chain=new {
                    chain=WrongChain?"test":"main", blocks=Height, bestblockhash=hash,
                    consensus=new{chaintip="42e13092"}, chainSupply=new{chainValueZat=1711000000000000L},
                    valuePools=new[]{"transparent","ironwood","sapling","orchard","lockbox","sprout","fdldf"}
                        .Zip(new long[]{12114000,4414000,245000,234000,85000,12000,6000})
                        .Select(p=>new{id=p.First,chainValueZat=p.Second*100000000})
                };
                obj=local?new{id=1,result=chain}:new{data=chain};
            }
            else if(u.AbsolutePath.StartsWith("/v1/blocks/",StringComparison.Ordinal))
                obj=new{data=new{height=3711765,hash,previous_block_hash=new string('b',64),timestamp=1798147200,transaction_count=16}};
            else if(u.AbsolutePath.EndsWith("/stats",StringComparison.Ordinal))
                obj=new{open="720.31",low="700.84",high="772",last="756.18",volume="185790.21"};
            else if(u.AbsolutePath.EndsWith("/candles",StringComparison.Ordinal))
            {
                int step=u.Query.Contains("86400")?86400:3600;
                long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds()/step*step;
                obj=Enumerable.Range(0,350).Select(i=>new decimal[]{now-i*step,0,0,0,
                    756-i/2m-(i*7%9)+3*(i%3)-i%13,0});
            }
            else {Bad=true;throw new InvalidDataException();}
            return new HttpResponseMessage(HttpStatusCode.OK){ Content=new StringContent(JsonSerializer.Serialize(obj)) };
        }
    }

    internal static async Task Test()
    {
        var replay=new Replay();
        var app=new Terminal(replay);
        void Check(bool ok,string name)
        {
            if(!ok || replay.Bad) throw new InvalidOperationException(name+" / "+app.Status.Text);
        }
        void Page(int index)=>((RadioButton)app.Navigation.Children[index]).IsChecked=true;
        void Capture(string name)=>Wallet.Capture(app,"terminal-"+name);
        try
        {
            Capture("offline");
            Check(replay.Seen.Count==0,"offline start");
            app.Cookie.Password="test:local";
            await app.ReadNode(false);
            Check(replay.Seen.Count==1 && replay.Seen.Single().IsLoopback && app.tip==null,"never switch");
            replay.LocalDown=false;
            await app.ReadNode(false);
            Check(app.tip?.Source=="127.0.0.1:8232","local RPC");
            replay.WrongChain=true;
            await app.ReadNode(true);
            Check(app.tip?.Source=="127.0.0.1:8232","chain");
            replay.WrongChain=false;
            replay.Height--;
            await app.ReadNode(true);
            Check(app.tip?.Height==3711765,"behind");
            replay.Height++;
            replay.Fork=true;
            await app.ReadNode(true);
            Check(app.tip?.Source=="127.0.0.1:8232","fork");
            replay.Fork=false;
            await app.ReadNode(true);
            Check(app.tip?.Source=="ZecBlock" && app.tip.Shielded==490500000000000L,"source and pool sum");
            await app.ReadBlock();
            Check(app.BlockNote.Text.Contains("16 tx"),"explorer");
            Capture("network");
            Page(1);
            await app.ReadMarket(false);
            app.Holding.Text="2";
            Check(app.Chart.Points.Count==24 && app.Valuation.Text=="1,512.36","watch value");
            Capture("markets");
            await app.ReadMarket(true);
            Check(app.Chart.Points.Count==30,"daily");
            replay.Delayed=true;
            var delayed=app.ReadMarket(false);
            Page(2);
            await delayed;
            replay.Delayed=false;
            Check(app.Chart.Points.Count==30,"no stale callback");
            app.Flip(app,new System.Windows.RoutedEventArgs());
            app.Quantity.Text="1";
            app.Partner.Password="test.only.key";
            using var doc=JsonDocument.Parse(replay.Signed);
            var req=doc.RootElement.GetProperty("quoteRequest");
            var when=req.GetProperty("deadline").GetDateTimeOffset().AddMinutes(-15);
            await app.GetQuote(when);
            Check(app.Output.Text=="0.07871313 ZEC" && app.Minimum.Text=="0.07792599 ZEC"
                && app.Partner.Password.Length==0 && replay.WithKey==1,"verified price");
            Capture("routes");
            var directory=Asset.Others;
            int atStart=replay.Seen.Count;
            Check(directory.Length==218 && directory.Select(a=>a.Name).Distinct().Count()==218 &&
                directory.Select(a=>a.Id).Distinct().Count()==218 && directory.Count(a=>a.IsBridge)==4,
                "unique asset directory");
            for(int index=0;index<directory.Length;index++)
            {
                var other=directory[index];
                Check(other.Id!=Asset.Native.Id && other.Decimals is >=1 and <=24,"foreign ID and scale");
                var atom="0."+new string('0',other.Decimals-1)+"1";
                Check(other.Display(other.Units(atom))==atom+" "+other.Symbol,"smallest unit");
                if(!other.CanPreview)
                {
                    try { Route.Create(index,false,"1",when); throw new InvalidOperationException("unavailable route"); }
                    catch(InvalidDataException) { }
                    continue;
                }
                foreach(var inbound in new[]{true,false})
                {
                    var route=Route.Create(index,inbound,"1",when);
                    var body=JsonSerializer.SerializeToElement(route.Body());
                    Check(route.From==(inbound?other:Asset.Native) && route.To==(inbound?Asset.Native:other) &&
                        body.GetProperty("dry").GetBoolean() && route.Amount=="1"+new string('0',route.From.Decimals) &&
                        body.GetProperty("refundTo").GetString()==route.From.Example &&
                        body.GetProperty("recipient").GetString()==route.To.Example,"route binding");
                }
            }
            var click=new System.Windows.RoutedEventArgs();
            app.ChooseAsset(app,click);
            app.AssetSearch.Text="unknown*network";
            Check(app.AssetList.Items.Count==0 && !app.PreviewQuote.IsEnabled,"empty lookup");
            app.AssetSearch.Text="bridged ZEC";
            Check(app.AssetList.Items.Count==4,"bridge list");
            Capture("directory");
            app.AssetSearch.Text="ZEC Aptos";
            app.PickAsset(app,click);
            Check(app.RouteMode.Text=="BRIDGE" && app.AssetId.Text.StartsWith("1cs_v1:aptos:") &&
                app.Output.Text=="· · ·" && app.PreviewQuote.IsEnabled,"bridge choice clears stale quote");
            app.ChooseAsset(app,click);
            app.AssetSearch.Text=directory.First(a=>!a.CanPreview).Id;
            app.PickAsset(app,click);
            Check(!app.PreviewQuote.IsEnabled && app.PreviewQuote.Content.ToString()=="Directory only","unavailable network");
            app.ChooseAsset(app,click);
            app.AssetSearch.Text=directory[0].Id;
            app.PickAsset(app,click);
            Check(app.asset==0 && replay.Seen.Count==atStart && app.PreviewQuote.IsEnabled,"offline selection");
            await app.GetQuote(when);
            Check(app.Output.Text=="0.07871313 ZEC","preview restored");
            app.Quantity.Text="1.1";
            Check(app.Output.Text=="· · ·","invalidate on edit");
            await app.GetQuote(when);
            Check(app.Output.Text=="· · ·","amount mismatch");
            app.Quantity.Text="1";
            await app.GetQuote(when.AddMinutes(21));
            Check(app.Output.Text=="· · ·","expired quote");
            replay.Signed=replay.Signed.Replace("7871313","8871313");
            await app.GetQuote(when);
            Check(app.Output.Text=="· · ·" && replay.WithKey==1,"tamper");
            int calls=replay.Seen.Count;
            foreach(string bad in new[]{"0","NaN","1e9","-1","1,000","1.0000000001"})
            {
                app.Quantity.Text=bad;
                await app.GetQuote(when);
            }
            Page(3);
            app.AddressInput.Text="private-input";
            await app.Inspect();
            Check(app.AddrNet.Text=="· · ·","bad checksum");
            app.AddressInput.Text="t1Hsc1LR8yKnbbe3twRp88p6vFfC5t7DLbs";
            await app.Inspect();
            Check(app.PublicReceiver.Text=="Yes","transparent exposure");
            Capture("privacy");
            Page(4);
            // Same public Orchard receiver as the quote fixture, encoded for each test network.
            const string testnet="utest1nvzd4wf8mxnext5mze9rzqc8feq2wpv27fdl396yy5lwaq6q6f3q6tnzw2h2ujtsgn9mnvgf6w9u7d4aq2dpxtnxespwlhyzavz9jujt";
            const string regtest="uregtest132gk8js5wskr3yke3j3xcs3wnvpd2xkqyad7phcvgx3llpnrxf8cawrljq84cr9mtcwzv8u44pmf7pd08l68cevuedlek4qrpcs7754m";
            void CheckCleared(string name) =>
                Check(!app.CopyRequest.IsEnabled && app.Qr.Source==null && app.UriBox.Text=="" &&
                    app.DueLabel.Text=="REQUEST AMOUNT" && app.InvoiceTitle.Text=="LOCAL REQUEST",name);
            async Task CheckInvoice(string address,string network,string unit)
            {
                app.InvoiceTo.Text=address;
                CheckCleared("address edit");
                await app.BuildInvoice();
                Check(app.UriBox.Text=="zcash:"+address+"?amount=0.02" &&
                    app.Qr.Source!=null && app.CopyRequest.IsEnabled &&
                    app.DueLabel.Text=="REQUEST AMOUNT   /   "+unit &&
                    app.InvoiceTitle.Text==network+"   /   0.02 "+unit,network+" request");
            }
            app.Due.Text="0.02";
            app.InvoiceTo.Text=app.AddressInput.Text;
            await app.BuildInvoice();
            CheckCleared("reject public");
            await CheckInvoice(req.GetProperty("recipient").GetString()!,"MAINNET","ZEC");
            Capture("payments");
            app.InvoiceTo.Text=testnet+"a";
            await app.BuildInvoice();
            CheckCleared("reject invalid testnet address");
            await CheckInvoice(regtest,"REGTEST","synthetic ZEC");
            await CheckInvoice(testnet,"TESTNET","TAZ");
            app.Due.Text="0.03";
            CheckCleared("amount edit");
            Check(replay.Seen.Count==calls,"local tools stay local");
            File.WriteAllText("desktop-pass.txt","verified");
        }
        finally {app.Close();}
    }
}
