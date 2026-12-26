using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ZecClient;

public partial class Terminal
{
    int poolPage;
    async void LoadPerp(object sender,RoutedEventArgs e)=>await RefreshPerp();
    Task RefreshPerp()=>Run("Requesting ZEC context from Hyperliquid…","Market context unavailable.",async token=>
    {
        var p=await data.ReadPerp(token);
        token.ThrowIfCancellationRequested();
        PerpMark.Text=p.Mark.ToString("N2",Inv);
        PerpOracle.Text=p.Oracle.ToString("N2",Inv);
        PerpRate.Text=(100*p.Funding).ToString("+0.000000;-0.000000;0.000000",Inv)+"%";
        PerpSize.Text=p.Interest.ToString("N2",Inv);
        PerpAge.Text=$"Hyperliquid   /   retrieved {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} UTC";
        return "Perpetual market snapshot. No position or account data.";
    });

    async void LoadPools(object sender,RoutedEventArgs e) { StopWatching(); await RefreshPools(1); }
    async void PreviousPools(object sender,RoutedEventArgs e) { StopWatching(); await RefreshPools(poolPage-1); }
    async void MorePools(object sender,RoutedEventArgs e) { StopWatching(); await RefreshPools(poolPage+1); }
    Task RefreshPools(int page)=>Run("Reading Solana pools from GeckoTerminal…","No usable pool response.",async token=>
    {
        var rows=await data.ReadPools(page,token);
        token.ThrowIfCancellationRequested();
        if(rows.Length==0) return "No matching pools on this page. Previous snapshot retained.";
        poolPage=page;
        pools=rows;
        poolTime=DateTime.UtcNow;
        ApplyPools();
        PrevPools.IsEnabled=page>1;
        NextPools.IsEnabled=page<10;
        return "Select a pool to see prices and trades. Filters apply to this page.";
    });

    void PoolChanged(object sender,SelectionChangedEventArgs e)
    {
        if (watching == "pool") StopWatching();
        var p=PoolList.SelectedItem as Pool;
        if (p != null) PoolList.ScrollIntoView(p);
        ResetPoolQuote();
        PoolWatch.IsEnabled = false;
        PoolQuoteButton.IsEnabled=p?.Paired!=null;
        LoadTapeButton.IsEnabled=p!=null;
        InspectCurveButton.Visibility = p?.SupportsCurve == true ? Visibility.Visible : Visibility.Collapsed;
        TapePair.Text=p?.Label??"Select a pool";
        PoolKeys.Text=p==null?"":$"Pool    {p.Address}\nBase    {p.Base}\nQuote   {p.Quote}";
        PoolLine.Points=null;
        TapeHint.Visibility=Visibility.Visible;
        PoolMeasure.Bind([]);
        PoolPrice.Text="Base token   /   USD";
        PoolTrades.Text="No trades loaded.";
        TapeAge.Text="";
    }

    async void LoadTape(object sender,RoutedEventArgs e)
    {
        StopWatching();
        await RefreshTape();
    }
    Task RefreshTape()=>Run("Reading hourly candles and recent trades…","Chart or trades unavailable.",async token=>
    {
        if(PoolList.SelectedItem is not Pool p) return "Select a pool first.";
        var tape=await data.ReadTape(p,token);
        token.ThrowIfCancellationRequested();
        if(!ReferenceEquals(p,PoolList.SelectedItem)) return "Selection changed. Result discarded.";
        var prices=tape.Closes;
        var low=prices.Min();
        var range=prices.Max()-low;
        var points=new PointCollection(prices.Select((v,i)=>new Point(420d*i/(prices.Length-1),
            range==0?45:87-84*(double)((v-low)/range))));
        points.Freeze();
        PoolLine.Points=points;
        PoolWatch.IsEnabled=true;
        TapeHint.Visibility=Visibility.Collapsed;
        PoolMeasure.Bind(prices);
        PoolPrice.Text=prices[^1].ToString(prices[^1] >= 1 ? "$#,0.00##" : "$0.00##########",Inv)+$"   /   {prices.Length} hourly bars";
        PoolTrades.Text=tape.Trades.Length==0?"No matching trades in 24h.":string.Join("\n",tape.Trades);
        TapeAge.Text=$"Retrieved {DateTime.UtcNow:HH:mm:ss} UTC   /   base token";
        return "First token in USD. Drag to measure, Shift-click to mark a price, right-click to clear.";
    });
}
