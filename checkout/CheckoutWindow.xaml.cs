using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ZecClient;

public partial class CheckoutWindow : Window
{
    readonly Listing listing;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    MarketSession? session;
    Buyer? buyer;
    Order? order;
    bool attempted, issued, busy, ended;
    long checkedAt;
    string receiver = "";

    internal CheckoutWindow(Listing listing)
    {
        this.listing = listing;
        InitializeComponent();
        using var stream = GetType().Assembly.GetManifestResourceStream("Ghost.png")!;
        Logo.Source = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        Icon = Logo.Source;
        TitleLine.Text = $"zkSNARK #{listing.Item}";
        Price.Text = FormattableString.Invariant($"{listing.Amount / 100000000m:0.########} ZEC");
        Step.Text = "01   Verify your account";
        Guide.Text = "Sign in with Zilk Road here. Sync your receiving wallet and open Activity to read the verification memo. Your IP and visit are visible to the site and its verification provider.";
        Status.Text = "Opening a private session with Zilk Road…";
        Loaded += async (_, _) => await Run(async () =>
        {
            session = new MarketSession(Web);
            await session.StartAsync();
            Status.Text = "Sign in, then check the account. No order has been placed.";
            Action.IsEnabled = true;
        }, "Could not open Zilk Road. Check WebView2 and your connection, then reopen checkout.");
        timer.Tick += (_, _) => UpdateTime();
        Closed += (_, _) => { ended = true; timer.Stop(); session?.Dispose(); };
    }

    async Task Run(Func<Task> operation, string error, bool retryAccount = false)
    {
        if (busy || ended) return;
        busy = true;
        Account.IsEnabled = Action.IsEnabled = External.IsEnabled = Refresh.IsEnabled = false;
        try { await operation(); }
        catch (Exception)
        {
            Status.Text = attempted && order == null
                ? "Order unconfirmed. Check your Zilk Road account before retrying. No payment sent."
                : error;
            if (buyer == null && !attempted && session != null && retryAccount)
                Action.IsEnabled = true;
            if (attempted) HidePayment();
        }
        finally
        {
            busy = false;
            Account.IsEnabled = Refresh.IsEnabled = true;
        }
    }

    void OpenReceivingWallet(object sender, RoutedEventArgs e)
    {
        try
        {
            using var wallet = Process.Start(new ProcessStartInfo(
                Path.Combine(AppContext.BaseDirectory, "ZecClient.exe"), "--mainnet")
            {
                UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory
            }) ?? throw new IOException();
            Status.Text = "Sync the receiving wallet. Open Activity and read the incoming memo there.";
        }
        catch (Exception) { Status.Text = "Could not start the receiving wallet. Check the installed package."; }
    }

    void ToggleAccount(object sender, RoutedEventArgs e)
    {
        if (busy || ended) return;
        if (SignIn.Visibility != Visibility.Visible)
        {
            HidePayment();
            Summary.Visibility = Refresh.Visibility = Visibility.Collapsed;
            SignIn.Visibility = Wallet.Visibility = Visibility.Visible;
            if (!attempted)
            {
                // Recheck both the delivery account and the ask after returning.
                buyer = null;
                Delivery.Clear();
                Account.Visibility = Visibility.Collapsed;
                Action.Content = "Check signed-in account";
                Action.Visibility = Visibility.Visible;
                Action.IsEnabled = true;
            }
            else if (order == null) Account.Visibility = Visibility.Collapsed;
            else Account.Content = "Return to order";
            Step.Text = "Zilk Road account";
            Guide.Text = "Check the account that receives the item. If your session expired, sign in again with the same account.";
            Status.Text = attempted ? "Check your activity before taking any further action." : "No order opened.";
            return;
        }

        if (order == null) return;
        SignIn.Visibility = Wallet.Visibility = Visibility.Collapsed;
        Account.Content = "View Zilk Road account";
        Summary.Visibility = Refresh.Visibility = Visibility.Visible;
        Step.Text = "03   Order status";
        Guide.Text = "Check the order again with the original account. Never pay twice.";
        Status.Text = "Return to the wallet for transaction confirmation.";
    }

    async Task<Buyer> ReadBuyer()
    {
        var result = listing.Account(await session!.Account());
        var info = await Inspector.Ask(new { op = "inspect", address = result.Address }, CancellationToken.None);
        if (info.GetProperty("network").GetString() != "mainnet" ||
            !(info.GetProperty("orchard").GetBoolean() || info.GetProperty("sapling").GetBoolean()))
            throw new InvalidDataException();
        return result;
    }

    async Task Identify()
    {
        Status.Text = "Checking the signed-in account and listing…";
        var account = await ReadBuyer();
        if (account.Owns)
        {
            Status.Text = "This account already owns the item. No order opened.";
            return;
        }
        listing.Check(await session!.Item(listing));
        buyer = account;
        Delivery.Text = account.Address;
        SignIn.Visibility = Wallet.Visibility = Visibility.Collapsed;
        Summary.Visibility = Account.Visibility = Visibility.Visible;
        Step.Text = "02   Review order";
        Guide.Text = "Check the delivery address against your Zilk Road account. Opening this order reserves no funds and does not guarantee delivery.";
        Status.Text = "Confirm the account, item and price. No payment will be sent.";
        Action.Content = "Open unpaid order";
        Action.IsEnabled = true;
        checkedAt = Environment.TickCount64;
    }

    async Task CreateOrder()
    {
        Status.Text = "Rechecking account and asking price…";
        if (await ReadBuyer() != buyer) throw new InvalidDataException();
        listing.Check(await session!.Item(listing));
        if (Environment.TickCount64 - checkedAt >= 120000) throw new InvalidDataException();
        attempted = true;
        Action.Visibility = Visibility.Collapsed;
        Status.Text = "Opening one order on Zilk Road…";
        if (ended) return;
        var value = (await session.Open(listing, buyer!)).GetProperty("order");
        order = listing.Payable(value, buyer!, null, DateTimeOffset.UtcNow);
        Instructions.Visibility = Refresh.Visibility = Visibility.Visible;
        Code.Text = order.Code;
        Deposit.Text = order.Invoice.Address;
        Step.Text = "03   Review payment";
        Guide.Text = "Choose one wallet. Check the full deposit address, amount and fee there. Signing and broadcast need separate approval in ZEC Client.";
        Terms.Text = "Save the order code before closing. The merchant’s deadline is separate from chain confirmation. Pay once only.";
        timer.Start();
        UpdateTime();
        await EnablePayment();
    }

    async Task<JsonElement> Inspect()
    {
        var invoice = order!.Invoice;
        var info = await Inspector.Ask(new { op = "purchase", address = invoice.Address, zats = invoice.Amount },
            CancellationToken.None);
        if (info.GetProperty("network").GetString() != "mainnet" ||
            !info.GetProperty("canRequest").GetBoolean()) throw new InvalidDataException();
        return info;
    }

    async Task EnablePayment()
    {
        if (issued || ended || !order!.Invoice.Fresh(DateTimeOffset.UtcNow)) return;
        var info = await Inspect();
        receiver = info.GetProperty("receiver").GetString()!;
        if (receiver != order.Invoice.Address)
        {
            Orchard.Visibility = Visibility.Visible;
            Receiver.Text = receiver;
        }
        if (!order.Invoice.Fresh(DateTimeOffset.UtcNow)) return;
        Action.Content = "Review in ZEC Client wallet";
        Action.Visibility = External.Visibility = Visibility.Visible;
        Action.IsEnabled = External.IsEnabled = true;
        Status.Text = "Awaiting the full deposit. Nothing has been sent by checkout.";
    }

    void HidePayment()
    {
        Action.Visibility = External.Visibility = Qr.Visibility = Visibility.Collapsed;
        Qr.Source = null;
    }

    void UpdateTime()
    {
        var invoice = order!.Invoice;
        var now = DateTimeOffset.UtcNow;
        Deadline.Text = $"Deposit deadline   {invoice.Expires.UtcDateTime:HH:mm:ss} UTC";
        if (!invoice.Fresh(now))
        {
            timer.Stop();
            HidePayment();
            Status.Text = "Payment window closed or too little time left. Check order status before doing anything else.";
        }
    }

    async Task<bool> VerifyOrder()
    {
        Status.Text = "Checking order and delivery…";
        var account = await ReadBuyer();
        if (account.Id != buyer!.Id || account.Address != buyer.Address) throw new InvalidDataException();
        var result = (await session!.Read(order!)).GetProperty("order");
        var state = listing.State(result, account, order);
        if (account.Owns || state != "awaiting_deposit" || Listing.DepositStarted(result))
        {
            issued = true;
            timer.Stop();
            HidePayment();
            bool paid = state is "paid" or "completed";
            Status.Text = paid && account.Owns ? "Zilk Road reports payment and lists this item in your account."
                : paid ? "Zilk Road reports payment. Delivery has not been verified yet."
                : "Payment unavailable. View your account here and check activity. Do not pay again.";
            return false;
        }
        listing.Payable(result, account, order, DateTimeOffset.UtcNow);
        return true;
    }

    async Task Handoff(bool qr)
    {
        HidePayment();
        if (issued || !await VerifyOrder()) return;
        var info = await Inspect();
        var invoice = order!.Invoice;
        if (ended || !invoice.Fresh(DateTimeOffset.UtcNow) || info.GetProperty("receiver").GetString() != receiver)
            throw new InvalidDataException();
        issued = true;
        if (qr)
        {
            var rows = info.GetProperty("matrix").EnumerateArray().Select(row => row.GetString()!).ToArray();
            int n = rows.Length + 8;
            var pixels = Enumerable.Repeat((byte)255, n * n).ToArray();
            for (int y = 0; y < rows.Length; y++)
                for (int x = 0; x < rows.Length; x++)
                    if (rows[y][x] == '1') pixels[(y + 4) * n + x + 4] = 0;
            Qr.Width = Qr.Height = n * 4;
            Qr.Source = BitmapSource.Create(n, n, 96, 96, PixelFormats.Gray8, null, pixels, n);
            Qr.Visibility = Visibility.Visible;
            Summary.ScrollToEnd();
        }
        else
        {
            Status.Text = "Waiting for the wallet to verify the invoice…";
            if (!await OpenWallet(invoice))
            {
                issued = false;
                Status.Text = "Wallet rejected the invoice. No payment started. Check the order again.";
                return;
            }
        }
        Guide.Text = "Complete payment only once in your chosen wallet. Check confirmation and delivery separately. Do not resend if a status update is delayed.";
        Status.Text = qr ? "Check the amount and fee in your wallet. The QR cannot enforce the deadline."
            : "Wallet accepted the invoice for review. Sign and broadcast separately.";
    }

    internal static async Task<bool> OpenWallet(InvoiceTerms invoice)
    {
        using var child = Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "ZecClient.exe"), "--purchase")
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
            WorkingDirectory = AppContext.BaseDirectory
        }) ?? throw new IOException();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await child.StandardInput.BaseStream.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(invoice), timeout.Token);
        child.StandardInput.Close();
        var reply = new byte[1];
        await child.StandardOutput.BaseStream.ReadExactlyAsync(reply, timeout.Token);
        return reply[0] switch
        {
            InvoiceTerms.Accepted => true,
            InvoiceTerms.Refused => false,
            _ => throw new InvalidDataException()
        };
    }

    const string Unavailable = "Could not verify the order or shielded receiver. Check status. Do not send again.";
    async void Next(object sender, RoutedEventArgs e)
    {
        if (buyer == null) await Run(Identify, "Check sign-in and the listing. No order opened.", true);
        else if (!attempted && Environment.TickCount64 - checkedAt < 1000)
            Status.Text = "Review the delivery address before opening an order.";
        else if (!attempted) await Run(CreateOrder, "Account or listing check failed. Reopen checkout. No order requested.");
        else if (order != null) await Run(() => Handoff(false), Unavailable);
    }
    async void Scan(object sender, RoutedEventArgs e) => await Run(() => Handoff(true), Unavailable);
    async void CheckStatus(object sender, RoutedEventArgs e) => await Run(async () =>
    {
        if (await VerifyOrder())
        {
            if (!issued) await EnablePayment();
            else Status.Text = "Zilk Road still awaits confirmation. Do not pay twice.";
        }
    }, Unavailable);
}
