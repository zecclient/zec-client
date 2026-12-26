using System;
using System.IO;
using System.Text.Json;
using System.Windows;

namespace ZecClient;

internal static class CheckoutTests
{
    static void Require(bool value)
    {
        if (!value) throw new InvalidOperationException();
    }

    internal static int Run()
    {
        var listing = Listing.Parse(["42","17","2000000"]);
        var now = DateTimeOffset.UtcNow;
        var buyer = new Buyer("one","u1" + new string('x', 30), false);
        var before = JsonSerializer.SerializeToElement(new { accountId = "one", address = buyer.Address, snarks = Array.Empty<object>() });
        Require(listing.Account(before) == buyer);
        var delivered = JsonSerializer.SerializeToElement(new {
            accountId = "one", address = buyer.Address,
            snarks = new[] { new { collection = "main", tokenNumber = 42 } }
        });
        Require(listing.Account(delivered).Owns);
        var snark = new { collection = "main", tokenNumber = 42, id = 42, purged = false, owned = true };
        var ask = new { id = 17, priceZec = "0.02000000" };
        listing.Check(JsonSerializer.SerializeToElement(new { snark, listing = ask }));
        foreach (var bad in new[] { ask with { id = 18 }, ask with { priceZec = "0.02000001" } })
        {
            try { listing.Check(JsonSerializer.SerializeToElement(new { snark, listing = bad })); return 4; }
            catch (InvalidDataException) { }
        }
        var raw = new { id = 2, code = "test_1", listingId = 17, priceZec = "0.02",
            remainingZec = "0.02", status = "awaiting_deposit", depositAddress = buyer.Address,
            buyerAddress = buyer.Address, expiresAt = now.AddMinutes(20).UtcDateTime };
        Order Read(object x, Order? prev = null) =>
            listing.Payable(JsonSerializer.SerializeToElement(x), buyer, prev, now);
        Require(!Listing.DepositStarted(JsonSerializer.SerializeToElement(new { depositedZec = "0.00000000" })));
        Require(Listing.DepositStarted(JsonSerializer.SerializeToElement(new { depositedZec = "0.00000001" })));
        Require(Listing.DepositStarted(JsonSerializer.SerializeToElement(new { depositedZec = "unknown" })));
        var order = Read(raw);
        Require(Read(raw, order) == order);
        foreach (var change in new object[] {
            raw with { listingId = 15 }, raw with { remainingZec = "0.01" }, raw with { status = "paid" },
            raw with { code = "test_2" }, raw with { priceZec = "0.020000001" },
            raw with { expiresAt = now.UtcDateTime }, raw with { depositAddress = buyer.Address + "q" },
            raw with { priceZec = "0.021" }, raw with { buyerAddress = "other" }
        })
        {
            try { Read(change, order); return 3; } catch (InvalidDataException) { }
        }
        Require(MarketSession.Allowed("https://zilkroad.com/account"));
        foreach (var invalid in new[] { "https://zilkroad.com/market", "https://example.org/account",
            "http://zilkroad.com/account", "https://zilkroad.com.example.org/account", "file:///account" })
            Require(!MarketSession.Allowed(invalid));
        Require(!order.Invoice.Fresh(now.AddMinutes(19)));
        if (Environment.GetEnvironmentVariable("ZEC_TEST_RECEIVER") is string address)
        {
            // Only the loopback payment replay supplies a disposable receiver.
            var invoice = Read(raw with { depositAddress = address }).Invoice;
            Require(CheckoutWindow.OpenWallet(invoice).GetAwaiter().GetResult());
            Require(!CheckoutWindow.OpenWallet(invoice with { Address = address + "x" }).GetAwaiter().GetResult());
            Require(!CheckoutWindow.OpenWallet(invoice with { Expires = now }).GetAwaiter().GetResult());
        }
        CheckoutWindow.TestNavigation(listing, buyer, order);
        return 0;
    }
}

public partial class CheckoutWindow
{
    internal static void TestNavigation(Listing listing, Buyer buyer, Order order)
    {
        // Never show the window. The hosted session starts on Loaded.
        var window = new CheckoutWindow(listing) { buyer = buyer };
        try
        {
            var click = new RoutedEventArgs();
            window.SignIn.Visibility = Visibility.Collapsed;
            window.Delivery.Text = buyer.Address;
            window.ToggleAccount(window.Account, click);
            if (window.buyer != null || window.Delivery.Text.Length != 0 ||
                window.SignIn.Visibility != Visibility.Visible || !window.Action.IsEnabled)
                throw new InvalidOperationException();

            window.SignIn.Visibility = Visibility.Collapsed;
            window.attempted = true;
            window.buyer = buyer;
            window.order = order;
            window.Qr.Visibility = Visibility.Visible;
            window.ToggleAccount(window.Account, click);
            window.ToggleAccount(window.Account, click);
            if (window.session != null || window.order != order || window.buyer != buyer ||
                window.Action.Visibility != Visibility.Collapsed || window.Qr.Visibility != Visibility.Collapsed ||
                window.Refresh.Visibility != Visibility.Visible || window.SignIn.Visibility != Visibility.Collapsed)
                throw new InvalidOperationException();
        }
        finally { window.Close(); }
    }
}
