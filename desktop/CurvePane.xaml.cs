using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace ZecClient;

public partial class CurvePane : UserControl
{
    readonly Terminal owner;
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    internal CurveBook? Book { get; private set; }
    bool buy = true;

    internal CurvePane(Terminal terminal)
    {
        owner = terminal;
        InitializeComponent();
    }

    internal void Clear()
    {
        LookupMint.Clear();
        ResetList();
    }

    void ResetList()
    {
        Book = null;
        SetIdentity(null);
        Rows.ItemsSource = null;
        Watch.IsEnabled = Next.IsEnabled = Previous.IsEnabled = false;
        Empty.Visibility = Visibility.Visible;
        Caption.Text = "Bonding curves";
        AsOf.Text = "Open curves appear first, sorted by ZEC reserves.";
        Hint.Text = "Load active pairs or check a mint below.";
        Amount.Clear();
    }

    void EditedMint(object sender, TextChangedEventArgs e)
    {
        owner.EndCurveWatch();
        if (Book?.Page == 0) ResetList();
    }

    void WatchClick(object sender, RoutedEventArgs e) => owner.WatchCurves();
    async void Discover(object sender, RoutedEventArgs e)
    {
        LookupMint.Clear();
        await owner.RefreshCurves(1);
    }
    async void Lookup(object sender, RoutedEventArgs e) => await owner.RefreshCurves(0);
    async void NextPage(object sender, RoutedEventArgs e)
    {
        if (Book is {Page: > 0 and < 5} b) await owner.RefreshCurves(b.Page + 1);
    }
    async void PreviousPage(object sender, RoutedEventArgs e)
    {
        if (Book is {Page: > 1} b) await owner.RefreshCurves(b.Page - 1);
    }
    void OpenPair(object sender, RoutedEventArgs e)
    {
        if (Book != null && Rows.SelectedItem is PumpCurve curve) owner.OpenCurvePair(Book, curve);
    }

    internal void ShowBook(CurveBook next, bool refresh)
    {
        var selected = Rows.SelectedItem as PumpCurve;
        var size = Amount.Text;
        bool wasBuy = buy;
        Book = next;
        Watch.IsEnabled = next.Items.Length > 0;
        Next.IsEnabled = next.Page is > 0 and < 5;
        Previous.IsEnabled = next.Page > 1;
        Caption.Text = next.Page == 0 ? "Mint lookup" : $"Page {next.Page}   /   ZEC reserves";
        SetIdentity(next.Page == 0 ? next.Items.FirstOrDefault() : null);
        Rows.ItemsSource = next.Items;
        Empty.Visibility = next.Items.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Hint.Text = next.Page == 0 ? "No supported ZEC curve for this mint." : "No supported curves here. Try another page.";
        AsOf.Text = next.Slot == 0 ? "No candidates on this page." :
            FormattableString.Invariant($"{next.Items.Length} {(next.Items.Length == 1 ? "curve" : "curves")}    /    Slot {next.Slot:N0}    /    {next.At:HH:mm:ss} UTC");
        var same = refresh ? next.Items.FirstOrDefault(c => c.Coin.Id == selected?.Coin.Id) : null;
        Rows.SelectedItem = same ?? next.Items.FirstOrDefault();
        if (same is { Complete: false, Address: var address } && address == selected?.Address)
        {
            buy = wasBuy;
            Amount.Text = size;
            Calculate();
        }
    }

    void SetIdentity(PumpCurve? curve)
    {
        SelectedMint.Visibility = curve == null ? Visibility.Visible : Visibility.Collapsed;
        Identity.Visibility = curve == null ? Visibility.Collapsed : Visibility.Visible;
        Rows.Visibility = Next.Visibility = Previous.Visibility = curve == null ? Visibility.Visible : Visibility.Collapsed;
        CurveAddress.Text = curve?.Address ?? "";
        Supply.Text = (curve?.InitialSupply / 1000000m)?.ToString("#,0.######", Inv) ?? "";
        Left.Text = (curve?.Tokens / 1000000m)?.ToString("#,0.######", Inv) ?? "";
    }

    void Selected(object sender, SelectionChangedEventArgs e)
    {
        buy = true;
        Amount.Clear();
        Mint.Clear();
        if (Rows.SelectedItem is not PumpCurve c)
        {
            Idle.Visibility = Visibility.Visible;
            Details.Visibility = Visibility.Collapsed;
            return;
        }
        if (Rows.Visibility == Visibility.Visible) Rows.ScrollIntoView(c);
        Idle.Visibility = Visibility.Collapsed;
        Details.Visibility = Visibility.Visible;
        Ticker.Text = Book?.Page == 0 ? c.ShortMint : c.Ticker;
        State.Text = c.State;
        Reserve.Text = c.Reserves + " ZEC";
        Share.Value = (double)c.Tokens / c.InitialSupply;
        Remaining.Text = FormattableString.Invariant($"{Share.Value:0.00%} of original supply left on curve");
        Mint.Text = c.Coin.Id;
        Venue.Visibility = Book?.Page > 0 && Book.Sources.Any(page => page.Any(p => Matches(p, c)))
            ? Visibility.Visible : Visibility.Collapsed;
        Calculator.Visibility = c.Complete ? Visibility.Collapsed : Visibility.Visible;
        Finished.Visibility = c.Complete ? Visibility.Visible : Visibility.Collapsed;
        Calculate();
    }

    internal static bool Matches(Pool p, PumpCurve curve) =>
        p.Base == curve.Coin.Id && p.Quote == PublicData.SolZec &&
        (curve.Complete ? p.Venue == "pumpswap" : p.Venue == "pump-fun" && p.Address == curve.Address);

    void Reverse(object sender, RoutedEventArgs e)
    {
        buy = !buy;
        Amount.Clear();
        Calculate();
        Amount.Focus();
    }
    void AmountEdited(object sender, TextChangedEventArgs e) => Calculate();

    void Calculate()
    {
        if (Output == null) return;
        Output.Text = Impact.Text = "";
        if (Rows.SelectedItem is not PumpCurve c || c.Complete) return;
        var input = buy ? PublicData.Settlement[0] : c.Coin;
        var output = buy ? c.Coin : PublicData.Settlement[0];
        Direction.Content = buy ? "Buy  ⇄" : "Sell  ⇄";
        Unit.Text = input.Symbol;
        if (Amount.Text.Length == 0)
        {
            Output.Text = "Enter an amount in " + input.Symbol;
            Impact.Text = "Estimate how the curve moves the price.";
            return;
        }
        if (!decimal.TryParse(Amount.Text, NumberStyles.AllowDecimalPoint, Inv, out decimal amount) || amount <= 0)
        {
            Output.Text = "Enter a positive amount.";
            return;
        }
        try
        {
            if (!ulong.TryParse(input.Units(Amount.Text), NumberStyles.None, Inv, out var units)) throw new FormatException();
            var depth = c.Depth(units, buy);
            Output.Text = "≈ " + output.Display(depth.Output.ToString(Inv));
            Impact.Text = depth.Impact < .01m ? "Under 0.01% price impact" : depth.Impact.ToString("0.00", Inv) + "% price impact";
        }
        catch (ArgumentOutOfRangeException) { Output.Text = "Outside the available curve range."; }
        catch (FormatException) { Output.Text = $"Use up to {input.Decimals} decimal places."; }
    }
}

public partial class Terminal
{
    CurvePane? curves;
    internal void EndCurveWatch() { if (watching == "curves") StopWatching(); }
    internal void WatchCurves() => SetWatch("curves");

    internal Task RefreshCurves(int page, bool refresh = false)
    {
        if (!refresh) StopWatching();
        var pane = curves ?? throw new InvalidOperationException();
        string mint = page == 0 ? pane.LookupMint.Text.Trim() : "";
        var prior = pane.Book;
        return Run("Reading finalized curve accounts…", "Could not verify the curve data. Check the mint and try again.", async token =>
        {
            var book = await data.ReadCurves(page, mint, token);
            token.ThrowIfCancellationRequested();
            if (book.Slot != 0 && prior != null && book.Slot < prior.Slot)
                throw new InvalidDataException();
            if (refresh && pane.Rows.SelectedItem is PumpCurve selected && !book.Items.Any(c => c.Coin.Id == selected.Coin.Id))
                return "Selected curve left this page. The last snapshot is still shown.";
            pane.ShowBook(book, refresh);
            return book.Items.Length == 0 ? "No matching ZEC curves." : book.Page == 0 ?
                "Finalized snapshot. Check the token mint before using this curve." :
                "Finalized snapshot. Verify the full mint before using a pair. Names can be copied.";
        });
    }

    void InspectCurve(object sender, RoutedEventArgs e)
    {
        if (pending != null || PoolList.SelectedItem is not Pool p || !p.SupportsCurve) return;
        SwitchTo(7);
        curves!.LookupMint.Text = p.Base;
        Status.Text = "Mint copied from Venues. Choose Check mint to read its curve on Solana.";
    }

    internal void OpenCurvePair(CurveBook book, PumpCurve curve)
    {
        if (pending != null || curves?.Book != book) return;
        for (int i = 0; i < book.Sources.Length; i++)
        {
            var source = book.Sources[i];
            var pair = source.FirstOrDefault(p => CurvePane.Matches(p, curve));
            if (pair == null) continue;
            SwitchTo(5);
            poolPage = book.Page * 2 - 1 + i;
            pools = source;
            poolTime = book.At;
            PoolQuery.Clear();
            ApplyPools();
            PoolList.SelectedItem = pair;
            PrevPools.IsEnabled = poolPage > 1;
            NextPools.IsEnabled = poolPage < 10;
            Status.Text = "Pair selected. Load detail for its chart or choose Quote for a Jupiter estimate.";
            return;
        }
        Status.Text = "No matching venue in this snapshot.";
    }
}
