using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Controls;
using System.Windows.Automation.Peers;
using Microsoft.Win32;

namespace ZecClient;

public partial class Suite
{
    internal static void TestHomeAmounts(ChainWallet wallet)
    {
        var s = new Suite { ShowInTaskbar = false, ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -24000, Top = -24000 };
        try
        {
            s.main = wallet;
            s.Show();
            s.WalletChanged();
            var home = s.overview!;
            var balance = new TextBlockAutomationPeer(home.Balance);
            var free = new TextBlockAutomationPeer(home.Free);
            void Hidden()
            {
                if (balance.GetName() != "Last balance hidden" || free.GetName() != "Available balance hidden")
                    throw new InvalidOperationException("Home balance not concealed");
            }
            void Toggle() => home.HideValues.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Hidden();
            if ((string)home.HideValues.Content != "Show balance") throw new InvalidOperationException("balance control");
            Toggle();
            if (string.IsNullOrEmpty(wallet.BalanceText) || balance.GetName() != "Last balance, " + wallet.BalanceText ||
                free.GetName() != "Available, " + wallet.AvailableText || home.Connection.Text != "Scanned")
                throw new InvalidOperationException("Home balance label");
            Toggle();
            Hidden();
            Toggle();
            home.Conceal();
            Hidden();
            if (home.Free.ToolTip != null || home.Balance.ToolTip != null)
                throw new InvalidOperationException("Home tooltips not cleared");
        }
        finally { s.main = null; s.Close(); }
    }

    internal static async Task Test()
    {
        static void Check(bool ok, string step)
        {
            if (!ok) throw new InvalidOperationException("Suite " + step);
        }
        var s = new Suite { ShowInTaskbar = false, ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -24000, Top = -24000 };
        try
        {
            s.Show();
            await Dispatcher.Yield(DispatcherPriority.Loaded);
            Check(s.main == null && s.terminal == null && s.test == null && s.lab == null, "lazy startup");
            Wallet.Capture(s, "suite-home", 1236, 812);
            s.Go("Terminal", 2);
            var firstTool = s.terminal!;
            firstTool.Quantity.Text = "1";
            firstTool.OrderMode.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(firstTool.OrderSlot.Content != null && s.main == null && s.test == null, "tools without wallets");
            s.OnPowerChange(s, new PowerModeChangedEventArgs(PowerModes.Suspend));
            await Dispatcher.Yield(DispatcherPriority.Loaded);
            Check(s.current == s.overview && firstTool.OrderSlot.Content == null && firstTool.Quantity.Text == "",
                "suspend clears external order without opening wallet");
            s.WalletAction("Create");
            var wallet = s.main!;
            Wallet.Capture(s, "suite-create", 1236, 812);
            Check(wallet.RepeatBox.IsVisible, "create");
            static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Click(wallet.Remote);
            Check(wallet.FieldError.IsVisible, "missing name");
            wallet.Profile.Text = "demo";
            Click(wallet.Remote);
            Check(wallet.SecretError.IsVisible && !wallet.FieldError.IsVisible, "missing passphrase");
            Click(wallet.SwitchSource);
            Check(wallet.Local.IsVisible && !wallet.Remote.IsVisible, "explicit local source");
            Wallet.Capture(s, "suite-local", 1236, 812);
            s.Width = 920;
            s.Height = 635;
            s.UpdateLayout();
            Wallet.Capture(s,"suite-local-compact",920,635);
            Check(wallet.ActualWidth is > 760 and < 940 && wallet.Local.IsVisible &&
                wallet.Local.TranslatePoint(new Point(wallet.Local.ActualWidth, wallet.Local.ActualHeight), wallet).Y <= wallet.ActualHeight,
                "compact wallet setup");
            Check(s.WorkArea.LayoutTransform.Value.M11 * wallet.LayoutTransform.Value.M11 >= .9, "compact wallet scale");
            s.Width = 1236;
            s.Height = 812;
            s.UpdateLayout();
            s.WalletAction("Restore");
            s.UpdateLayout();
            Wallet.Capture(s, "suite-restore", 1236, 812);
            Check(wallet.RestoreBackup.IsVisible && !wallet.RepeatBox.IsVisible && wallet.GuideArt.Model == "Restore", "restore");
            s.WalletAction("Open");
            s.UpdateLayout();
            Check(wallet.OpenWallet.IsVisible && wallet.GuideArt.Model == "Shield", "open");
            Wallet.Capture(s, "suite-open", 1236, 812);
            Click(wallet.SavedButton);
            Check(wallet.Notice.Text.Contains("No saved wallets"), "empty picker");
            var home = Environment.GetEnvironmentVariable("ZEC_MAINNET_HOME")!;
            foreach (var name in new[] { "one", "two", "three" })
            {
                var path = Directory.CreateDirectory(Path.Combine(home, "profile-" + name));
                File.WriteAllBytes(Path.Combine(path.FullName, "recovery.age"), []);
            }
            Click(wallet.SavedButton);
            Check(wallet.SavedNames.Items.Count == 3, "saved wallet picker");
            wallet.SavedNames.SelectedIndex = 1;
            Check(wallet.Profile.Text == "three" && wallet.SavedNames.Items.Count == 0, "select and hide names");
            s.Go("Home");
            var dashboard = s.overview!;
            Check(dashboard.Count.Text == "3 local" && dashboard.Deck.Children.Count == 5, "wallet cards");
            dashboard.Search.Text = "two";
            Click((Button)dashboard.Deck.Children[0]);
            Check(s.current == wallet && wallet.Profile.Text == "two" && dashboard.Search.Text == "", "wallet search");
            s.Width = 920;
            s.Height = 635;
            s.UpdateLayout();
            Wallet.Capture(s, "suite-compact", 920, 635);
            s.Width = 1236;
            s.Height = 812;
            s.UpdateLayout();
            s.Go("Testnet");
            s.UpdateLayout();
            Wallet.Capture(s, "suite-testnet", 1236, 812);
            Check(s.test != null && s.test != s.main, "isolated wallets");
            foreach (int tab in new[] { 0, 1, 2, 3, 4, 5 })
            {
                s.Go("Terminal",tab);
                s.UpdateLayout();
                Check(s.terminal!.ToolTitle.Text == "Terminal", "terminal heading");
                Wallet.Capture(s, "suite-tool-" + tab, 1236, 812);
            }
            s.Go("Terminal",2);
            s.Go("Terminal",4);
            var tools = s.terminal!;
            tools.RequestPayment("sample");
            Check(tools.InvoiceTo.Text == "sample" && tools.Due.Text.Length == 0, "wallet to payment request");
            tools.Holding.Text = "2";
            tools.Due.Text = "1";
            var market = (RadioButton)s.RailItems.Children[3];
            market.IsChecked = true;
            Check(tools.ToolTitle.Text == "NFT market" && s.LocationName == "NFTs", "market selection");
            ((RadioButton)s.RailItems.Children[0]).IsChecked = true;
            Check(s.current == s.overview && !market.IsChecked.GetValueOrDefault(), "home selection");
            market.IsChecked = true;
            Check(s.current == tools && s.LocationName == "NFTs", "return to gallery");
            Wallet.Capture(s, "suite-nfts", 1236, 812);
            s.Width = 920;
            s.Height = 635;
            s.UpdateLayout();
            Wallet.Capture(s, "suite-nfts-compact", 920, 635);
            s.Width = 1236;
            s.Height = 812;
            s.UpdateLayout();
            s.BeginCheckout(new Collectible(42,null,"","",17,2000000,null,null,false,false));
            var order = s.checkout!;
            Check(await order.Ready.Task.WaitAsync(TimeSpan.FromSeconds(7)), "checkout startup");
            s.WalletAction("Activity");
            Check(s.current == wallet && s.checkout == order, "return to receiving wallet");
            s.Go("Checkout");
            if (Environment.GetEnvironmentVariable("ZEC_TEST_RECEIVER") is string address)
            {
                var invoice = new InvoiceTerms(42,17,2000000,address,DateTimeOffset.UtcNow.AddMinutes(20));
                async Task<bool> Offer(InvoiceTerms terms)
                {
                    try { return await s.AcceptInvoice(JsonSerializer.SerializeToUtf8Bytes(terms), order); }
                    catch (InvalidDataException) { return false; }
                }
                Check(!await Offer(invoice with { Amount = 1 }), "changed amount");
                Check(!await Offer(invoice with { Expires = DateTimeOffset.UtcNow }), "expired");
                Check(!await Offer(invoice with { Address = address + "x" }), "invalid receiver");
                Check(await Offer(invoice) && s.current == wallet, "invoice review");
                Check(!await Offer(invoice), "duplicate");
            }
            Check(Application.Current.Windows.Count == 1, "one window");
            s.OnSessionSwitch(s, new SessionSwitchEventArgs(SessionSwitchReason.SessionLock));
            await Dispatcher.Yield(DispatcherPriority.Loaded);
            Check(s.current == s.overview && s.checkout == null && !wallet.Unlocked, "lock all");
            Check(tools.InvoiceTo.Text == "" && tools.Due.Text == "" && tools.Holding.Text == "" &&
                !tools.InvoiceTo.CanUndo && !tools.Holding.CanUndo, "clear terminal on lock");
            File.WriteAllText("desktop-pass.txt","verified");
        }
        finally { s.Close(); }
    }
}
