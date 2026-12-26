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
        internal string Ask = "0.12500001";
        internal CurveCase Curve;
        internal int Listing = 71;
        internal bool Duplicate, Sold, Expired;

        internal object CollectionResponse()
        {
            object Item(int id, string lineage, string? ask, int listing, bool busy = false, bool auction = false) =>
                new { id, rank = id, listed = ask != null, listingId = listing, ask, bid = "0.12", last = "0.11",
                    listedAt = DateTimeOffset.UtcNow.AddMinutes(id == 42 ? -1 : -8), buying = busy, auction, purged = false,
                    traits = new { Lineage = lineage, Skin = "Blue", Eyes = "Green", Head = "None", Accessory = "None" } };
            return new {
                at = DateTimeOffset.UtcNow.AddMinutes(Expired ? -30 : 0), supply = 7, minted = 8, purged = 1,
                tokens = new[] {
                    Item(42, "Noir", "1", 42), Item(10052, "Forged", Sold ? null : Ask, Listing),
                    Item(Duplicate ? 42 : 9, "Gemini", null, 0), Item(3, "Grid", "0.05", 3, busy: true),
                    Item(7, "Dune", "0.1", 7, auction: true), Item(11, "Noir", null, 0),
                    Item(13, "Bare", null, 0), new { id = 4, purged = true }
                }
            };
        }
        internal long Height=3711765;
        internal bool Bad;
        internal int WithKey;
        internal ExternalSwap? Order;
        internal string State="PROCESSING", Memo="123";
        internal int JupiterCase;
        internal int SupplyDigits=6;
        internal int SupplySlot=123456;
        internal const string DepositId="11111111111111111111111111111111";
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
                if (Order != null)
                {
                    var fields = doc.RootElement;
                    if (fields.GetProperty("dry").GetBoolean() || fields.GetProperty("refundTo").GetString() != Order.Refund ||
                        fields.GetProperty("recipient").GetString() != Order.Recipient ||
                        fields.GetProperty("amount").GetString() != Order.Route.Amount) Bad = true;
                }
                else if (!doc.RootElement.GetProperty("dry").GetBoolean()) Bad = true;
                if (request.Method!=HttpMethod.Post ||
                    body.Contains("test.only.key") || body.Contains("private-input")) Bad=true;
                return new HttpResponseMessage(HttpStatusCode.OK){ Content=new StringContent(Signed) };
            }
            if (u.AbsoluteUri is "https://zilkroad.com/api/art/42" or "https://zilkroad.com/api/art/10052")
            {
                if (request.Method != HttpMethod.Get || request.Content != null || request.Headers.Authorization != null ||
                    request.Headers.Contains("X-API-Key") || request.Headers.Contains("Cookie")) Bad = true;
                var art = new StreamContent(typeof(Terminal).Assembly.GetManifestResourceStream("Ghost.png")!);
                art.Headers.ContentType = new("image/png");
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = art };
            }
            if (u.AbsoluteUri == PublicData.CollectionUrl)
            {
                if (request.Method != HttpMethod.Get || request.Content != null || request.Headers.Authorization != null ||
                    request.Headers.Contains("X-API-Key") || request.Headers.Contains("Cookie")) Bad = true;
                return new HttpResponseMessage(HttpStatusCode.OK) {
                    Content = new StringContent(JsonSerializer.Serialize(CollectionResponse()), System.Text.Encoding.UTF8, "application/json")
                };
            }
            string hash=new(Fork?'c':'a',64);
            object obj;
            if(u.AbsoluteUri==PublicData.StatusUrl+DepositId+"&depositMemo=123")
            {
                if(request.Method!=HttpMethod.Get || request.Headers.Contains("X-API-Key")) Bad=true;
                obj=new{status=State,updatedAt=DateTimeOffset.UtcNow,
                    quoteResponse=new{quote=new{depositAddress=DepositId,depositMemo=Memo},
                    quoteRequest=new{dry=false,originAsset=Asset.Native.Id,destinationAsset=Asset.Others[0].Id}}};
            }
            else if (u.AbsoluteUri == PublicData.StatusUrl + new string('1', 31) + "3")
            {
                if (request.Method != HttpMethod.Get || request.Headers.Contains("X-API-Key")) Bad = true;
                obj = new { status = "SUCCESS", updatedAt = DateTimeOffset.UtcNow,
                    quoteResponse = new { quote = new { depositAddress = new string('1', 31) + "3" },
                    quoteRequest = new { dry = false, originAsset = Asset.Others[0].Id, destinationAsset = Asset.Native.Id } } };
            }
            else if (u.AbsoluteUri == PublicData.SolanaRpc)
            {
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                var args = root.GetProperty("params");
                if (root.GetProperty("method").GetString() == "getMultipleAccounts")
                {
                    if (request.Method != HttpMethod.Post) Bad = true;
                    obj = CurveFixture(root, Curve);
                }
                else
                {
                    string? mint = args[0].GetString();
                    if (request.Method != HttpMethod.Post || root.GetProperty("method").GetString() != "getTokenSupply" ||
                        root.GetProperty("id").GetInt32() != 1 || root.GetProperty("jsonrpc").GetString() != "2.0" ||
                        args.GetArrayLength() != 2 || args[1].GetProperty("commitment").GetString() != "finalized" ||
                        (mint != PublicData.SolZec && mint != new string('A',44))) Bad = true;
                    obj = new { jsonrpc = "2.0", id = 1, result = new { context = new {slot = SupplySlot},
                        value = new {amount = "123400000001", decimals = mint == PublicData.SolZec ? 8 : SupplyDigits} } };
                }
            }
            else if (u.AbsoluteUri.StartsWith(PublicData.Jupiter, StringComparison.Ordinal))
            {
                string input = PublicData.SolZec, output = new string('A',44);
                if (request.Method != HttpMethod.Get || body.Length != 0 ||
                    u.AbsoluteUri != PublicData.Jupiter + "inputMint=" + input + "&outputMint=" + output +
                        "&amount=1000000&slippageBps=100") Bad = true;
                obj = new { inputMint = input, outputMint = JupiterCase == 1 ? input : output,
                    swapMode = "ExactIn", inAmount = JupiterCase == 2 ? "999999" : "1000000",
                    outAmount = "7500000", otherAmountThreshold = JupiterCase == 3 ? "6700000" : "7425000",
                    taker = JupiterCase == 4 ? input : null, transaction = JupiterCase == 5 ? "transaction" : null,
                    slippageBps = 100, feeBps = 10, routePlan = new[] { new { swapInfo = new {
                        inputMint = input, outputMint = output, label = "Orca" } } } };
            }
            else if(u.AbsoluteUri==PublicData.Perps)
            {
                if(request.Method!=HttpMethod.Post || body!="{\"type\":\"metaAndAssetCtxs\"}") Bad=true;
                obj=new object[]{new{universe=new[]{new{name="BTC"},new{name="ZEC"}}},
                    new object[]{new{},new{funding="-0.00003",markPx="74.1",oraclePx="74.2",openInterest="12234.5"}}};
            }
            else if(u.AbsoluteUri.StartsWith(PublicData.Pools,StringComparison.Ordinal))
            {
                if(request.Method!=HttpMethod.Get) Bad=true;
                obj=VenueFixture(u.AbsoluteUri);
            }
            else if(local || u.AbsolutePath=="/v1/network/blockchain-info")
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

    static object VenueFixture(string url)
    {
        var x=new string('A',44);
        var y=new string('B',44);
        var z=PublicData.SolZec;
        var now=DateTimeOffset.UtcNow;
        object Token(string id,string symbol)=>new{id="solana_"+id,type="token",attributes=new{address=id,symbol,decimals=6}};
        object Ref(string id)=>new{data=new{id="solana_"+id}};
        object Pair(string a,string b,char id,string volume)=>new{
            id="solana_"+new string(id,44),attributes=new{address=new string(id,44),reserve_in_usd="125000",volume_usd=new{h24=volume}},
            relationships=new{base_token=Ref(a),quote_token=Ref(b),dex=new{data=new{id="example"}}}};
        object Trade(string a,string b)=>new{attributes=new{from_token_address=a,to_token_address=b,
            block_timestamp=now,volume_in_usd="102.99"}};
        if(url==PublicData.Pairs+"1") return new{
            included=new[]{Token(x,"SAMPLE"),Token(y,"USD"),Token(z,"ZEC")},
            data=new[]{Pair(x,y,'E',"100000"),Pair(z,y,'F',"30000"),Pair(x,z,'G',"50000")}};
        if(!url.StartsWith(PublicData.Pools+"pools/"+new string('G',44)+"/",StringComparison.Ordinal))
            throw new InvalidDataException();
        if(url.EndsWith("/trades",StringComparison.Ordinal)) return new{data=new[]{Trade(z,x),Trade(x,y)}};
        var bars=new[]{1,2,3}.Select(i=>new long[]{now.AddHours(-i).ToUnixTimeSeconds(),0,0,0,i==2?19:22,0});
        return new{data=new{attributes=new{ohlcv_list=bars}}};
    }

    internal static async Task Test()
    {
        var replay=new Replay();
        var app=new Terminal(replay);
        void Check(bool ok,string name)
        {
            if(!ok || replay.Bad) throw new InvalidOperationException(name+" / "+app.Status.Text);
        }
        void Page(int index)=>app.Navigation.Children.OfType<RadioButton>()
            .Single(button=>(string)button.Tag==index.ToString(Inv)).IsChecked=true;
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
            Check(Math.Abs(app.Ratio.Fraction - (double)app.tip!.Shielded / app.tip.Supply) < 1e-9, "shielded gauge");
            await app.ReadBlock();
            Check(app.BlockNote.Text.Contains("16 tx"),"explorer");
            app.SetWatch("node");
            Check(app.watch.IsEnabled, "network watch opt-in");
            app.StopWatching();
            Check(!app.watch.IsEnabled, "network watch stopped");
            Capture("network");
            Page(1);
            await app.ReadMarket(false);
            app.Holding.Text="2";
            Check(app.Chart.Points.Count==24 && app.Valuation.Text=="1,512.36","watch value");
            Check(Math.Abs(app.PricePosition.Value - (756.18 - 700.84) / (772 - 700.84)) < 1e-9, "24 hour price position");
            app.PriceMeasure.MeasureRange(0,3);
            app.PriceMeasure.MeasureLevel(5);
            Check(app.PriceMeasure.Count == 2, "price level and chart range");
            Capture("markets");
            await app.ReadMarket(true);
            Check(app.Chart.Points.Count==30 && app.PriceMeasure.Count==0,"daily chart resets marks");
            app.SetWatch("market");
            Check(app.watch.IsEnabled, "market watch");
            Page(0);
            Check(!app.watch.IsEnabled,"stop on tab change");
            Page(1);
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
            var original = replay.Signed;
            int start = original.IndexOf('{');
            replay.Signed = original.Insert(start + 1, "\"quote\":{},");
            await app.GetQuote(when);
            Check(app.Output.Text=="· · ·","reject ambiguous quote");
            replay.Signed=original.Replace("7871313","8871313");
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
            var accepted = await TestOrderTerms(app.AddressInput.Text, doc.RootElement);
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
            Page(5);
            Check(replay.Seen.Count==calls,"no venue call on navigation");
            await app.RefreshPerp();
            Check(app.PerpMark.Text=="74.10" && app.PerpRate.Text=="-0.003000%","perp mapped by symbol");
            await app.RefreshSupply();
            Check(app.SolSupply.Text == "1,234.00000001" && app.supplySlot == 123456, "exact mint supply");
            replay.SupplySlot--;
            await app.RefreshSupply();
            Check(app.supplySlot == 123456 && app.Status.Text.Contains("verify"), "no stale supply");
            await app.RefreshPools(1);
            Check(app.PoolList.Items.Count==2 && app.PoolKeys.Text.Contains(PublicData.SolZec),"pool membership");
            Check(app.PoolList.SelectedItem?.ToString() == "SAMPLE/ZEC  example, 24 hour volume 50,000 USD, liquidity 125,000 USD",
                "readable pool summary");
            var beforeFilter = replay.Seen.Count;
            app.PoolQuery.Text = "sample";
            Check(app.PoolList.Items.Count==1 && replay.Seen.Count==beforeFilter, "local pool filter");
            app.PoolQuery.Clear();
            await app.RefreshTape();
            Check(app.TapeHint.Visibility==System.Windows.Visibility.Collapsed && app.PoolLine.Points.Count==3 && app.PoolTrades.Text.Contains("BUY") &&
                !app.PoolTrades.Text.Contains("SELL"),"chart and matching trades");
            app.PoolMeasure.MeasureRange(0,2);
            app.PoolMeasure.MeasureLevel(1);
            Check(app.PoolMeasure.Count == 2, "pool price level and chart range");
            app.PoolWatch.RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
            Check(app.watch.IsEnabled && app.watching == "pool", "opt in to one pool");
            Capture("venues");
            void Click(Button button) => button.RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
            int priorQuotes = replay.Seen.Count;
            Click(app.PoolQuoteButton);
            Check(!app.watch.IsEnabled && !app.PoolWatch.IsEnabled, "no watching during quote");
            app.PoolInput.Text = "0.000000001";
            await app.RefreshPoolQuote();
            Check(replay.Seen.Count == priorQuotes, "precision checked locally");
            app.PoolInput.Text = "0.01";
            replay.SupplyDigits = 5;
            await app.RefreshPoolQuote();
            Check(replay.Seen.Count == priorQuotes + 1 && replay.Seen.Last().AbsoluteUri == PublicData.SolanaRpc,
                "reject inconsistent mint precision before Jupiter");
            replay.SupplyDigits = 6;
            for (int i = 5; i >= 0; i--)
            {
                replay.JupiterCase = i;
                app.nextQuote = 0;
                await app.RefreshPoolQuote();
                if (i != 0) Check(app.PoolOutput.Text == "Receive SAMPLE" && app.PoolSources.Text == "", "reject quote " + i);
            }
            Check(app.PoolOutput.Text == "7.5 SAMPLE" && app.PoolFloor.Text.Contains("7.425 SAMPLE") &&
                app.PoolSources.Text.Contains("Orca"), "Jupiter quote and minimum");
            Capture("quote");
            app.PoolInput.Text = "1";
            Check(app.PoolSources.Text == "" && !app.PoolOutput.Text.Contains("7.5"), "edit clears estimate");
            Click(app.PayUsdc);
            Check(app.PoolFrom.Text == "USDC" && app.PoolInput.Text == "", "change settlement token");
            app.FlipPoolQuote(app, new System.Windows.RoutedEventArgs());
            Check(app.PoolFrom.Text == "SAMPLE" && app.PoolOutput.Text == "Receive USDC", "reverse quote");
            app.PoolInput.Text = "1";
            app.PoolList.SelectedIndex=1;
            Check(!app.PoolWatch.IsEnabled && app.TapeHint.Visibility==System.Windows.Visibility.Visible && app.PoolTrades.Text=="No trades loaded." && app.TapeAge.Text=="" && app.PoolMeasure.Count==0,"clear stale trades");
            Page(7);
            await app.TestCurves(replay, Check);
            Page(6);
            Check(app.PoolSwap.Visibility == System.Windows.Visibility.Collapsed && app.PoolInput.Text == "", "clear previous quote");
            int beforeBook = replay.Seen.Count;
            Check(!app.Checkout.IsEnabled && !app.LoadArt.IsEnabled, "empty collection");
            await app.RefreshCollection();
            Check(app.Collectibles.Items.Count == 2 && app.ItemAsk.Text == "0.12500001" &&
                app.CollectibleTitle.Text == "zkSNARK #10052", "fixed listing order and precision");
            await app.gallery;
            Check(app.Portrait.Source != null && app.visible.All(i => i.Art != null) &&
                replay.Seen.Count == beforeBook+3 && app.artCache.Count == 2, "visible artwork only");
            Capture("collectibles");
            app.Collectibles.SelectedIndex = 1;
            Check(ReferenceEquals(app.Portrait.Source, app.visible[1].Art), "selected portrait");
            app.Collectibles.SelectedIndex = 0;
            app.TextOnly.IsChecked = true;
            app.ArtModeChanged(app.TextOnly, new System.Windows.RoutedEventArgs());
            int afterArt = replay.Seen.Count;
            Check(app.artCache.Count == 0 && app.Portrait.Source == null && app.visible.All(i => i.Art == null),
                "text only clears artwork");
            app.SortItems(app.SortListings, new System.Windows.RoutedEventArgs());
            Check(app.CollectibleTitle.Text == "zkSNARK #42" && app.ListingTime.Text.EndsWith(" UTC") &&
                app.ItemAsk.Text == "1" && replay.Seen.Count == afterArt, "newest first by time");
            app.SortItems(app.SortListings, new System.Windows.RoutedEventArgs());
            Check(app.CollectibleTitle.Text == "zkSNARK #10052", "return to lowest ask");
            app.SaveCollectible(app.SaveItem, new System.Windows.RoutedEventArgs());
            app.CollectibleSearch.Text = "noir";
            Check(app.Collectibles.Items.Count == 1 && app.CollectibleTitle.Text == "zkSNARK #42", "trait match");
            app.CollectibleSearch.Text = "#10052";
            Check(app.SaveItem.Content.ToString() == "Saved" && replay.Seen.Count == afterArt, "local filter");
            app.CollectibleSearch.Clear();
            async Task Recheck() => await app.RefreshCollection((Collectible)app.Collectibles.SelectedItem);
            await Recheck();
            Check(app.TakeCheckout(DateTimeOffset.UtcNow,app.checkedAt+30000) == null, "expired handoff");
            await Recheck();
            var now = DateTimeOffset.UtcNow;
            Check(app.TakeCheckout(now,app.checkedAt) is { Id: 10052, Listing: 71, Ask: 12500001 } &&
                app.TakeCheckout(now,app.checkedAt) == null, "single in-app checkout");
            replay.Ask = "0.13";
            await Recheck();
            Check(app.checkedItem == null && app.ItemAsk.Text == "0.13", "price changed");
            replay.Listing++;
            await Recheck();
            Check(app.checkedItem == null, "same price, new listing");
            await Recheck();
            app.Collectibles.SelectedIndex = 1;
            Check(app.checkedItem == null, "selection changed");
            app.Collectibles.SelectedIndex = 0;
            replay.Duplicate = true;
            await Recheck();
            Check(app.checkedItem == null && app.Status.Text.Contains("invalid market"), "duplicate ID");
            replay.Duplicate = false;
            replay.Expired = true;
            await Recheck();
            Check(app.checkedItem == null && app.Status.Text.Contains("invalid market"), "stale collection");
            replay.Expired = false;
            replay.Ask = "0.000000001";
            await Recheck();
            Check(app.checkedItem == null && app.Status.Text.Contains("invalid market"), "fraction of a zatoshi");
            replay.Sold = true;
            await Recheck();
            Check(app.checkedItem == null && app.Collectibles.Items.Count == 1, "sold before checkout");
            app.ChangeFilter(app.FilterButton, new System.Windows.RoutedEventArgs());
            Check(app.NextItems.IsEnabled && !app.PrevItems.IsEnabled && app.visible.Length == 6, "bounded gallery");
            app.ItemPage(app.NextItems, new System.Windows.RoutedEventArgs());
            Check(app.PrevItems.IsEnabled && !app.NextItems.IsEnabled && app.visible.Length == 1
                && app.Portrait.Source == null && !app.LoadArt.IsEnabled, "second page");
            app.CollectibleSearch.Text = "10052";
            Check(!app.Checkout.IsEnabled && app.Collectibles.Items.Count == 1, "unlisted is view only");
            Check(replay.Seen.Skip(afterArt).All(u => u.AbsoluteUri == PublicData.CollectionUrl),
                "collection fetch never includes a selection");
            replay.Delayed = true;
            var interruptedBook = app.RefreshCollection();
            Page(2);
            await interruptedBook;
            replay.Delayed = false;
            Check(app.checkedItem == null && app.pending == null, "navigation cancels collection request");
            app.Tracking.IsExpanded=true;
            app.Deposit.Text=Replay.DepositId;
            app.DepositMemo.Text="123";
            int prior=replay.Seen.Count;
            await app.ReadStatus();
            Check(replay.Seen.Count==prior,"no tracking without consent");
            foreach(var state in new[]{"PENDING_DEPOSIT","KNOWN_DEPOSIT_TX","INCOMPLETE_DEPOSIT","PROCESSING","SUCCESS","FAILED","REFUNDED"})
            {
                replay.State=state;
                app.AllowStatus.IsChecked=true;
                await app.ReadStatus();
                Check(app.AllowStatus.IsChecked==false && app.TrackState.Text==state.Replace('_',' '),"one-time lookup");
            }
            replay.Memo="999";
            app.AllowStatus.IsChecked=true;
            await app.ReadStatus();
            Check(app.TrackState.Text=="NO LOOKUP" && app.TrackTime.Text=="","memo mismatch clears previous result");
            replay.Memo="123";
            replay.State="UNKNOWN";
            app.AllowStatus.IsChecked=true;
            await app.ReadStatus();
            Check(app.TrackState.Text=="NO LOOKUP","unknown status");
            app.Deposit.Text+="&param=value";
            app.AllowStatus.IsChecked=true;
            await app.ReadStatus();
            Check(replay.Seen.Count==prior+9,"reject invalid deposit locally");
            Page(4);
            Check(app.Deposit.Text=="" && app.DepositMemo.Text=="" && !app.Tracking.IsExpanded,"forget deposit on navigation");
            await app.TestOrderView(replay, accepted, Page, Capture);
            var host = new System.Windows.Window {
                Content = app, ShowInTaskbar = false, ShowActivated = false,
                WindowStartupLocation = System.Windows.WindowStartupLocation.Manual, Left = -24000, Top = -24000
            };
            try
            {
                host.Show();
                Page(0);
                await app.ReadNode(true);
                var previous = app.tip;
                app.SetWatch("node");
                await app.RefreshWatch();
                Check(app.watch.IsEnabled && !ReferenceEquals(app.tip,previous), "refresh selected source");
                replay.WrongChain=true;
                await app.RefreshWatch();
                Check(!app.watch.IsEnabled && !app.NodeWatch.IsEnabled, "stop on rejected refresh");
                Page(1);
                await app.ReadMarket(false);
                var last = app.market;
                app.SetWatch("market");
                await app.RefreshWatch();
                Check(app.watch.IsEnabled && !ReferenceEquals(last,app.market), "market refresh");
                app.LeaveTool();
                Check(!app.watch.IsEnabled, "stop on suite navigation");
            }
            finally { host.Close(); }
            File.WriteAllText("desktop-pass.txt","verified");
        }
        finally {app.Close();}
    }
}
