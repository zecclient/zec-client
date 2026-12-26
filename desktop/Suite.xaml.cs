using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ZecClient;

public partial class Suite : Window
{
    internal ChainWallet? main, test;
    internal Terminal? terminal;
    internal Wallet? lab;
    internal Dashboard? overview;
    internal CheckoutPane? checkout;
    FrameworkElement? current;
    string location = "";
    bool closed;
    internal string LocationName => location;

    internal Suite(string start = "Home")
    {
        // Only the window uses the icon. Keep the decoder on its UI thread.
        var resources = Application.Current.Resources;
        if (!resources.Contains("GhostImage")) resources.Add("GhostImage", App.Image("Ghost"));
        InitializeComponent();
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        SizeChanged += (_, _) => Fit();
        StateChanged += (_, _) => Root.Margin = WindowState == WindowState.Maximized
            ? new Thickness(18,8,18,18) : new Thickness(10,0,10,10);
        PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            if (e.Key is >= Key.D1 and <= Key.D6)
            {
                e.Handled = true;
                string[] pages = ["Home", "Wallet", "Terminal", "NFTs", "Lab", "Testnet"];
                Go(pages[e.Key - Key.D1]);
            }
            else if (e.Key == Key.L)
            {
                e.Handled = true;
                LockAll(this, new RoutedEventArgs());
            }
        };
        Go(start);
        WatchWindowsSession();
    }

    void Fit()
    {
        double scale = Math.Min(1, Math.Min((ActualWidth - 48) / 1194, (ActualHeight - 95) / 732));
        if (scale <= .4) return;
        WorkArea.LayoutTransform = scale < .998 ? new ScaleTransform(scale, scale) : Transform.Identity;
        FitWallet();
    }

    void FitWallet()
    {
        if (current is not ChainWallet wallet) return;
        // Keep the rail in place and let wallet panels reflow before scaling down their labels.
        double scale = WorkArea.LayoutTransform.Value.M11;
        double factor = Math.Min(1.25, 1 / scale);
        wallet.LayoutTransform = factor > 1.002 ? new ScaleTransform(factor, factor) : Transform.Identity;
    }

    internal static bool Motion => SystemParameters.ClientAreaAnimation &&
        Environment.GetEnvironmentVariable("ZEC_DESKTOP_TEST") != "1";

    void NavSelected(object sender, RoutedEventArgs e)
    {
        // Keyboard and accessibility selection can change a radio button without a click.
        var page = (string)((RadioButton)sender).Tag;
        if (location != page) Go(page);
    }

    void MinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void MaximizeClick(object sender, RoutedEventArgs e) => WindowState =
        WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    void ExitClick(object sender, RoutedEventArgs e) => Close();
    void ReturnOrder(object sender, RoutedEventArgs e) => Go("Checkout");

    void SelectRail()
    {
        foreach (var item in RailItems.Children.OfType<RadioButton>().Append(TestNav))
            item.IsChecked = (string)item.Tag == location;
    }

    internal void Go(string page, int tool = -1)
    {
        if (closed) return;
        if (current is ChainWallet wallet && wallet.InReview && !locking && location != page)
        {
            ContextLabel.Text = "Finish or cancel the current wallet action first.";
            SelectRail();
            return;
        }
        FrameworkElement next;
        switch (page)
        {
            case "Wallet": next = main ??= new ChainWallet(true); break;
            case "Testnet": next = test ??= new ChainWallet(false); break;
            case "Lab":
                if (lab == null) { lab = new Wallet(); _ = lab.Connect(); }
                next = lab;
                break;
            case "Terminal":
            case "NFTs":
                terminal ??= new Terminal();
                next = terminal;
                terminal.SwitchTo(page == "NFTs" ? 6 : tool);
                break;
            case "Checkout":
                if (checkout == null) return;
                next = checkout;
                break;
            default:
                page = "Home";
                next = overview ??= new Dashboard(this);
                overview.Refresh(main);
                break;
        }
        location = page;
        SelectRail();
        if (current != next)
        {
            Keyboard.ClearFocus();
            if (current is Dashboard dash) dash.Conceal();
            if (current is Terminal t) t.LeaveTool();
            if (current is ChainWallet account) account.LeaveWallet();
            if (current != null) current.Visibility = Visibility.Collapsed;
            current = next;
            if (!Views.Children.Contains(next)) Views.Children.Add(next);
            FitWallet();
            next.Visibility = Visibility.Visible;
            if (Motion && next != checkout)
                next.BeginAnimation(OpacityProperty, new DoubleAnimation(.4, 1, TimeSpan.FromMilliseconds(160)) { FillBehavior = FillBehavior.Stop });
        }
        string name = page switch
        {
            "Lab" => "Regtest", "Wallet" or "Home" => "mainnet", "Testnet" => "testnet", _ => page
        };
        Title = "ZEC Client   /   " + name;
        ContextLabel.Text = page switch
        {
            "Lab" => "Offline lab   /   Simulated funds",
            "Testnet" => "Testnet   /   Test coins only",
            "NFTs" => "zkSNARKs   /   Zilk Road",
            "Terminal" => "Terminal   /   On-demand connections",
            "Checkout" => "Checkout   /   Mainnet",
            _ => "Zcash mainnet   /   Real ZEC"
        };
    }

    internal void WalletAction(string action, string? name = null)
    {
        Go("Wallet");
        if (current == main) main?.Navigate(action, name);
    }

    internal void ToolChanged(int index)
    {
        if (current != terminal || location is not ("Terminal" or "NFTs")) return;
        location = index == 6 ? "NFTs" : "Terminal";
        ContextLabel.Text = index == 6 ? "zkSNARKs   /   Zilk Road" : "Terminal   /   On-demand connections";
        SelectRail();
    }

    internal void BeginCheckout(Collectible item)
    {
        if (checkout != null)
        {
            Go("Checkout");
            ContextLabel.Text = "Finish or close your existing checkout first.";
            return;
        }
        checkout = new CheckoutPane(this, item);
        BackToOrder.Visibility = Visibility.Visible;
        Go("Checkout");
    }

    internal void EndCheckout()
    {
        if (checkout == null) return;
        if (current == checkout) Go("NFTs");
        var old = checkout;
        checkout = null;
        Views.Children.Remove(old);
        old.Dispose();
        BackToOrder.Visibility = Visibility.Collapsed;
    }

    internal async Task<bool> AcceptInvoice(byte[] data, CheckoutPane origin)
    {
        var invoice = await App.ValidateInvoice(data);
        if (!origin.Matches(invoice) || closed || current != origin || origin != checkout) return false;
        var wallet = main ??= new ChainWallet(true);
        if (!wallet.CanTakeInvoice) return false;
        wallet.PrepareCheckout(invoice);
        Go("Wallet");
        return current == wallet;
    }

    internal void WalletChanged()
    {
        if (current == overview && !locking) overview?.Refresh(main);
        else overview?.Conceal();
    }

    bool locking;
    internal void LockAll(object sender, RoutedEventArgs e)
    {
        locking = true;
        main?.LockView();
        test?.LockView();
        terminal?.LeaveTool();
        terminal?.ClearWalletData();
        overview?.Conceal();
        EndCheckout();
        Go("Home");
        locking = false;
        ContextLabel.Text = "Wallets locked   /   Checkout closed";
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (lab?.Signing == true)
        {
            ContextLabel.Text = "The lab is saving a transfer. Close after it finishes.";
            e.Cancel = true;
        }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        closed = true;
        StopWatchingSession();
        overview?.Close();
        checkout?.Dispose();
        terminal?.Close();
        main?.Close();
        test?.Close();
        lab?.Close();
        base.OnClosed(e);
    }
}
