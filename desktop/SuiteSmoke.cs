using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace ZecClient;

public partial class Suite
{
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
            s.WalletAction("Create");
            var wallet = s.main!;
            Wallet.Capture(s, "suite-create", 1236, 812);
            Check(wallet.RepeatBox.IsVisible, "create");
            s.WalletAction("Restore");
            s.UpdateLayout();
            Check(wallet.RestoreBackup.IsVisible && !wallet.RepeatBox.IsVisible, "restore");
            s.WalletAction("Open");
            s.UpdateLayout();
            Check(wallet.OpenWallet.IsVisible, "open");
            s.Go("Testnet");
            Check(s.test != null && s.test != s.main, "isolated wallets");
            s.Go("Terminal",2);
            s.Go("NFTs");
            Wallet.Capture(s, "suite-nfts", 1236, 812);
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
            s.LockAll(s, new RoutedEventArgs());
            Check(s.current == s.overview && s.checkout == null && !wallet.Unlocked, "lock all");
            File.WriteAllText("desktop-pass.txt","verified");
        }
        finally { s.Close(); }
    }
}
