using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace ZecClient;

public partial class SwapPane : UserControl
{
    readonly Terminal terminal;
    readonly int index;
    readonly bool inbound;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    DepositTerms? terms;
    long cutoff;
    bool closed;

    internal SwapPane(Terminal terminal, int index, bool inbound, string quantity)
    {
        this.terminal = terminal;
        this.index = index;
        this.inbound = inbound;
        var other = Asset.Others[index];
        if (!ExternalSwap.Supported(other)) throw new InvalidDataException();
        InitializeComponent();
        Amount.Text = quantity;
        SendLabel.Text = "Send from " + (inbound ? other : Asset.Native).Name;
        const string zec = "transparent Zcash address";
        const string sol = "Solana wallet address";
        DestinationLabel.Text = "Receive at your " + (inbound ? zec : sol);
        RefundLabel.Text = "Refund to your " + (inbound ? sol : zec);
        Mint.Text = ExternalSwap.Mint(other);
        MintLabel.Text = other.IsBridge ? "Bridged ZEC mint on Solana" : "USDC mint on Solana";
        if (Mint.Text == "") Token.Visibility = Visibility.Collapsed;
        timer.Tick += (_, _) => UpdateCutoff();
    }

    void Edited(object sender, RoutedEventArgs e)
    {
        if (Consent != null) Consent.IsChecked = false;
    }

    internal void Close()
    {
        closed = true;
        timer.Stop();
        terms = null;
        Amount.Clear();
        Refund.Clear();
        Payout.Clear();
        Key.Clear();
        DepositAddress.Clear();
        Expected.Text = Least.Text = SendAmount.Text = Costs.Text = Cutoff.Text = "";
    }

    void RequestClick(object sender, RoutedEventArgs e) => terminal.StartOrder(this);

    internal async Task<string> RequestTerms(PublicData provider, CancellationToken token)
    {
        if (closed || terms != null || Consent.IsChecked != true) return "Confirm sharing for this request.";
        Consent.IsChecked = false;
        var key = Key.Password;
        Key.Clear();
        Pricing.IsExpanded = false;
        var route = Route.Create(index, inbound, Amount.Text, DateTimeOffset.UtcNow);
        var swap = new ExternalSwap(route, Refund.Text, Payout.Text);
        var result = await provider.RequestOrder(swap, key, token);
        if (result == null) return "Check the transparent Zcash and Solana addresses. No addresses were sent.";
        token.ThrowIfCancellationRequested();
        if (closed || Refund.Text != swap.Refund || Payout.Text != swap.Recipient ||
            route.From.Units(Amount.Text) != route.Amount || !result.Active(DateTimeOffset.UtcNow))
            throw new InvalidDataException();
        Present(result);
        return "Signed terms checked. Confirm your addresses and minimum before sending.";
    }

    internal void Present(DepositTerms result)
    {
        if (closed || terms != null) throw new InvalidOperationException();
        var route = result.Swap.Route;
        terms = result;
        Amount.IsReadOnly = Refund.IsReadOnly = Payout.IsReadOnly = true;
        Pricing.Visibility = Consent.Visibility = Request.Visibility = Intro.Visibility = Visibility.Collapsed;
        Receipt.Visibility = Visibility.Visible;
        Expected.Text = result.Estimate.Output + " on " + ExternalSwap.Chain(route.To);
        Least.Text = "Minimum " + result.Estimate.Minimum + " at 1% slippage";
        Costs.Text = (result.WithdrawalFee == "Not quoted" ? "Withdrawal fee    " : "Withdrawal fee included    ") + result.WithdrawalFee +
            "\nFee if refunded    " + result.RefundFee;
        SendAmount.Text = "Send exactly " + route.From.Display(route.Amount) + " on " + ExternalSwap.Chain(route.From);
        cutoff = Environment.TickCount64 + (long)(result.SendBy - DateTimeOffset.UtcNow).TotalMilliseconds;
        timer.Start();
        UpdateCutoff();
    }

    bool UpdateCutoff()
    {
        if (closed || terms == null || !timer.IsEnabled) return false;
        var now = DateTimeOffset.UtcNow;
        if (terms.Active(now) && Environment.TickCount64 < cutoff)
        {
            var left = terms.SendBy - now;
            Cutoff.Text = $"Send within {left.Minutes}:{left.Seconds:00}    /    Deposit deadline {terms.Swap.Route.Deadline:HH:mm:ss} UTC";
            return true;
        }
        timer.Stop();
        DepositAddress.Clear();
        Receipt.Visibility = Visibility.Collapsed;
        Expired.Visibility = Visibility.Visible;
        terminal.Status.Text = "Deposit instructions expired. Never reuse an old deposit address.";
        return false;
    }

    internal void RevealClick(object sender, RoutedEventArgs e)
    {
        if (!UpdateCutoff() || terms == null) return;
        DepositAddress.Text = terms.Deposit;
        Instructions.Visibility = Visibility.Visible;
        Reveal.Visibility = Visibility.Collapsed;
        terminal.Status.Text = "Use your external wallet. This client does not send the deposit.";
    }

    void CopyTerms(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText("https://docs.near-intents.org/security-compliance/terms-of-service");
            terminal.Status.Text = "Terms link copied. Paste it into your browser to read the terms.";
        }
        catch (Exception) { terminal.Status.Text = "Clipboard unavailable."; }
    }

    void CopyClick(object sender, RoutedEventArgs e)
    {
        if (!UpdateCutoff() || terms == null || DepositAddress.Text != terms.Deposit) return;
        try
        {
            Clipboard.SetText(terms.Deposit);
            terminal.Status.Text = "Deposit address copied. Clipboard history may retain it.";
        }
        catch (Exception) { terminal.Status.Text = "Clipboard unavailable."; }
    }

    internal void TrackClick(object sender, RoutedEventArgs e)
    {
        if (!closed && terms != null) terminal.ShowTracking(terms);
    }
}

public partial class Terminal
{
    internal async void StartOrder(SwapPane pane)
    {
        if (OrderSlot.Content != pane) return;
        await Run("Checking addresses and requesting deposit terms…",
            "Could not verify the deposit. Do not send funds.", token => pane.RequestTerms(data, token));
    }

    void ToggleOrder(object sender, RoutedEventArgs e)
    {
        if (pending != null) return;
        if (OrderSlot.Content != null)
        {
            ClearOrder();
            Status.Text = "External wallet details cleared.";
            return;
        }
        if (DirectoryPanel.Visibility == Visibility.Visible || !ExternalSwap.Supported(Asset.Others[asset])) return;
        Partner.Clear();
        ClearQuote();
        Tracking.IsExpanded = false;
        Tracking.Visibility = PreviewPane.Visibility = PreviewNote.Visibility = FeeHint.Visibility = Visibility.Collapsed;
        OrderSlot.Content = new SwapPane(this, asset, fromExternal, Quantity.Text);
        OrderSlot.Visibility = Visibility.Visible;
        OrderMode.Content = "Back to preview";
        SwapHeading.Text = (fromExternal ? Asset.Others[asset] : Asset.Native).Name + "  →  " +
            (fromExternal ? Asset.Native : Asset.Others[asset]).Name;
        Status.Text = "Check the network and wallet addresses. A request does not move funds.";
        Scroll.ScrollToHome();
    }

    void ClearOrder()
    {
        if (OrderSlot?.Content is not SwapPane pane) return;
        pane.Close();
        OrderSlot.Content = null;
        OrderSlot.Visibility = Visibility.Collapsed;
        Tracking.Visibility = PreviewPane.Visibility = PreviewNote.Visibility = FeeHint.Visibility = Visibility.Visible;
        OrderMode.Content = "Use external wallets";
        SwapHeading.Text = "Preview a rate";
    }

    internal void ShowTracking(DepositTerms receipt)
    {
        ClearOrder();
        ClearTracking(this, new RoutedEventArgs());
        Tracking.IsExpanded = true;
        Deposit.Text = receipt.Deposit;
        tracked = receipt;
        Status.Text = "Ready to track. Confirm before checking with 1Click.";
        Scroll.UpdateLayout();
        Scroll.ScrollToEnd();
    }
}
