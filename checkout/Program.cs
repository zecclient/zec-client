using System;
using System.Threading;
using System.Windows;

namespace ZecClient;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            if (args is ["--checkout-test"] && Environment.GetEnvironmentVariable("ZEC_DESKTOP_TEST") == "1")
                return CheckoutTests.Run();
            var listing = Listing.Parse(args);
            using var instance = new Mutex(true, @"Local\ZecClient.Checkout", out bool first);
            if (!first)
            {
                MessageBox.Show("Finish the open checkout first.", "ZEC Client");
                return 2;
            }
            return new Application().Run(new CheckoutWindow(listing));
        }
        catch (Exception) { return 1; }
    }
}
