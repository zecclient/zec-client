using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Threading.Tasks;

namespace ZecClient;

public partial class Terminal
{
    ulong supplySlot;
    bool reverseQuote;
    int settlementIndex, quoteVersion;
    long nextQuote;

    async void LoadSupply(object sender, RoutedEventArgs e) => await RefreshSupply();

    Task RefreshSupply() => Run("Checking Solana mainnet…", "Could not verify bridged supply.", async token =>
    {
        var supply = await data.ReadSupply(PublicData.SolZec, token);
        token.ThrowIfCancellationRequested();
        if (supply.Slot < supplySlot) throw new InvalidDataException();
        supplySlot = supply.Slot;
        SolSupply.Text = (supply.Units / 100000000m).ToString("#,0.00######", Inv);
        SupplyAge.Text = $"Solana   /   slot {supply.Slot:N0}   /   {DateTime.UtcNow:HH:mm:ss} UTC";
        return "Finalized mint supply on Solana. It is separate from the native Zcash supply.";
    });

    void ResetPoolQuote()
    {
        quoteVersion++;
        PoolSwap.Visibility = Visibility.Collapsed;
        PoolChart.Visibility = LoadTapeButton.Visibility = Visibility.Visible;
        PoolWatch.IsEnabled = PoolLine.Points?.Count > 1;
        PoolQuoteButton.Content = "Quote";
        PoolInput.Clear();
        PairedIdentity.ToolTip = null;
        PoolOutput.Text = PoolFrom.Text = PoolFloor.Text = PoolSources.Text = PairedIdentity.Text = "";
        reverseQuote = false;
    }

    Asset? PairedAsset => (PoolList.SelectedItem as Pool)?.Paired;

    void TogglePoolQuote(object sender, RoutedEventArgs e)
    {
        if (PoolSwap.Visibility == Visibility.Visible) { ResetPoolQuote(); return; }
        if (PairedAsset is not Asset asset) return;
        StopWatching();
        PoolWatch.IsEnabled = false;
        PoolSwap.Visibility = Visibility.Visible;
        PoolChart.Visibility = LoadTapeButton.Visibility = Visibility.Collapsed;
        PoolQuoteButton.Content = "Chart";
        PairedIdentity.Text = asset.Symbol + "   /   " + asset.Id[..5] + "…" + asset.Id[^4..];
        PairedIdentity.ToolTip = asset.Id;
        PoolDisclosure.Text = asset.Id is PublicData.SolMint or PublicData.UsdcMint ?
            "Jupiter sees the pair, amount and IP. It may route through other pools." :
            "Solana RPC checks the mint. Jupiter sees the pair, amount and IP.";
        for (int i = 0; i < PublicData.Settlement.Length; i++)
            SettleOptions.Children[i].IsEnabled = PublicData.Settlement[i].Id != asset.Id;
        SelectSettlement(0);
    }

    void PickSettlement(object sender, RoutedEventArgs e) =>
        SelectSettlement(SettleOptions.Children.IndexOf((Button)sender));

    void SelectSettlement(int index)
    {
        if (index < 0 || index >= SettleOptions.Children.Count || !SettleOptions.Children[index].IsEnabled) return;
        settlementIndex = index;
        for (int i = 0; i < SettleOptions.Children.Count; i++)
        {
            var b = (Button)SettleOptions.Children[i];
            b.Background = (Brush)FindResource(i == index ? "Gold" : "Rule");
            b.Foreground = (Brush)FindResource(i == index ? "Ink" : "Text");
        }
        PoolInput.Clear();
        ClearPoolEstimate();
        PoolInput.Focus();
    }

    void FlipPoolQuote(object sender, RoutedEventArgs e)
    {
        reverseQuote = !reverseQuote;
        SelectSettlement(settlementIndex);
    }

    (Asset From, Asset To) PoolPair(Asset other)
    {
        var selected = PublicData.Settlement[settlementIndex];
        return reverseQuote ? (other, selected) : (selected, other);
    }

    void EditPoolQuote(object sender, TextChangedEventArgs e) => ClearPoolEstimate();

    void ClearPoolEstimate()
    {
        quoteVersion++;
        if (PoolSwap.Visibility != Visibility.Visible || PairedAsset is not Asset other) return;
        if (pending == null) Status.Text = "Jupiter estimate only. No wallet connection required.";
        var (from, to) = PoolPair(other);
        PoolFrom.Text = from.Symbol;
        PoolOutput.Text = "Receive " + to.Symbol;
        PoolFloor.Text = "1% slippage. Quote only.";
        PoolSources.Text = "";
    }

    async void RequestPoolQuote(object sender, RoutedEventArgs e) => await RefreshPoolQuote();

    Task RefreshPoolQuote() => Run("Checking Jupiter routes…", "No matching Jupiter quote. Check the token and amount.", async token =>
    {
        ClearPoolEstimate();
        if (PoolSwap.Visibility != Visibility.Visible || PairedAsset is not Asset other) return "Choose a pool first.";
        var (from, to) = PoolPair(other);
        var amount = PoolInput.Text;
        var version = quoteVersion;
        if (string.IsNullOrEmpty(amount)) return "Enter the amount to quote.";
        if (Environment.TickCount64 < nextQuote) return "Wait two seconds between Jupiter quotes.";
        from.Units(amount);
        nextQuote = Environment.TickCount64 + 2000;
        var quote = await data.QuotePool(from, to, amount, token);
        token.ThrowIfCancellationRequested();
        if (version != quoteVersion) return "Pair changed. Request a new quote.";
        PoolOutput.Text = quote.Estimate;
        PoolFloor.Text = "Minimum " + quote.Minimum + "   /   1% slippage";
        PoolSources.Text = $"{quote.Retrieved:HH:mm:ss} UTC   /   {quote.Sources}";
        return $"Jupiter estimate. Fee {(quote.FeeBps / 100m).ToString("0.##", Inv)}%. No wallet connected or transaction created.";
    });
}
