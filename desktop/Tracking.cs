using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace ZecClient;

sealed record RouteStatus(string State,string Description,string Pair,DateTimeOffset Updated)
{
    internal static string Explain(string state)=>state switch
    {
        "PENDING_DEPOSIT"=>"Awaiting deposit. An unobserved payment may already be in flight. Check the source wallet first.",
        "KNOWN_DEPOSIT_TX"=>"A deposit transaction was reported. Check confirmations on the source chain.",
        "INCOMPLETE_DEPOSIT"=>"Incomplete deposit. Compare the original receipt and source transaction before contacting the provider. Do not top up automatically.",
        "PROCESSING"=>"The provider is processing the route. No further deposit is requested.",
        "SUCCESS"=>"Provider reports completion. Verify the receiving transaction and amount in the destination wallet.",
        "REFUNDED"=>"Provider reports a refund. Confirm the amount and fee in the original refund wallet.",
        "FAILED"=>"Execution failed. A failure is not proof of a refund. Reconcile the original transfer before retrying.",
        _=>throw new InvalidDataException()
    };

    internal static RouteStatus Read(JsonElement result,string address,string memo,DateTimeOffset now)
    {
        var response=result.GetProperty("quoteResponse");
        var quote=response.GetProperty("quote");
        var request=response.GetProperty("quoteRequest");
        var expectedMemo=quote.TryGetProperty("depositMemo",out var m)?m.GetString()??"":"";
        if(request.GetProperty("dry").GetBoolean() || quote.GetProperty("depositAddress").GetString()!=address ||
            expectedMemo!=memo) throw new InvalidDataException();
        Asset Lookup(string field)
        {
            var id=request.GetProperty(field).GetString();
            if(id==Asset.Native.Id) return Asset.Native;
            return Asset.Others.Single(a=>a.Id==id);
        }
        var from=Lookup("originAsset");
        var to=Lookup("destinationAsset");
        if((from==Asset.Native)==(to==Asset.Native)) throw new InvalidDataException();
        var at=result.GetProperty("updatedAt").GetDateTimeOffset();
        if(at>now.AddSeconds(30) || at.Year<2024) throw new InvalidDataException();
        var state=result.GetProperty("status").GetString()!;
        return new RouteStatus(state,Explain(state),from.Name+"  →  "+to.Name,at);
    }
}

sealed partial class PublicData
{
    internal const string StatusUrl="https://1click.chaindefuser.com/v0/status?depositAddress=";
    internal async Task<RouteStatus> Track(string address,string memo,CancellationToken token)
    {
        static bool Allowed(char c)=>char.IsAsciiLetterOrDigit(c)||c is ':' or '.' or '-' or '_';
        if(address.Length is <20 or >256 || !address.All(Allowed) || memo.Length>64 || !memo.All(Allowed))
            throw new InvalidDataException();
        var url=StatusUrl+Uri.EscapeDataString(address);
        if(memo.Length>0) url+="&depositMemo="+Uri.EscapeDataString(memo);
        var result=await Fetch(url,null,token).ConfigureAwait(false);
        return RouteStatus.Read(result,address,memo,DateTimeOffset.UtcNow);
    }
}

public partial class Terminal
{
    void TrackEdited(object sender,RoutedEventArgs e)
    {
        if(TrackState==null) return;
        TrackState.Text="NO LOOKUP";
        TrackDescription.Text="A status lookup does not confirm on-chain settlement.";
        TrackPair.Text=TrackTime.Text="";
        AllowStatus.IsChecked=false;
    }

    void ClearTracking(object sender,RoutedEventArgs e)
    {
        Deposit.Clear();
        DepositMemo.Clear();
        TrackEdited(sender,e);
    }

    async void TrackClick(object sender,RoutedEventArgs e)=>await ReadStatus();

    Task ReadStatus()=>Run("Looking up one route with NEAR 1Click…",
        "Unrecognized or mismatched route. No settlement confirmed.",async token=>
    {
        if(AllowStatus.IsChecked!=true) return "Confirm the one-time disclosure before lookup.";
        var address=Deposit.Text;
        var memo=DepositMemo.Text;
        TrackEdited(this,new RoutedEventArgs());
        var status=await data.Track(address,memo,token);
        token.ThrowIfCancellationRequested();
        if(Deposit.Text!=address || DepositMemo.Text!=memo) return "Input changed. Status discarded.";
        TrackState.Text=status.State.Replace('_',' ');
        TrackDescription.Text=status.Description;
        TrackPair.Text=status.Pair;
        TrackTime.Text=$"Provider update   /   {status.Updated.UtcDateTime:yyyy-MM-dd HH:mm:ss} UTC";
        return "1Click report only. Verify funds in the receiving wallet.";
    });
}
