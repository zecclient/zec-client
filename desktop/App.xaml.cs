using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Threading.Tasks;

namespace ZecClient;

public partial class App : Application
{
    readonly Task<BitmapFrame>? skyline = Environment.GetCommandLineArgs() is [_, "--terminal" or "--terminal-test"]
        ? null : Task.Run(() => Image("Skyline"));

    static BitmapFrame Image(string name)
    {
        using var stream = typeof(App).Assembly.GetManifestResourceStream(name + ".png")
            ?? throw new InvalidDataException(name);
        var image = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        image.Freeze();
        return image;
    }

    internal static async Task<InvoiceTerms> ReadInvoice(Stream pipe)
    {
        var bytes = new byte[2049];
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        int size = await pipe.ReadAtLeastAsync(bytes, bytes.Length, false, limit.Token);
        if (size == 0 || size >= bytes.Length) throw new InvalidDataException();
        var invoice = JsonSerializer.Deserialize<InvoiceTerms>(bytes.AsSpan(0, size), new JsonSerializerOptions
        {
            AllowDuplicateProperties = false,
            UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
        });
        if (invoice == null || !invoice.Fresh(DateTimeOffset.UtcNow)) throw new InvalidDataException();
        var info = await Inspector.Ask(new { op = "purchase", address = invoice.Address, zats = invoice.Amount }, limit.Token);
        if (info.GetProperty("network").GetString() != "mainnet" || !info.GetProperty("canRequest").GetBoolean())
            throw new InvalidDataException();
        return invoice with { Address = info.GetProperty("receiver").GetString()! };
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // WPF reads the icon's decoder on the UI thread even for a frozen frame.
        Resources.Add("GhostImage", Image("Ghost"));
        if (skyline != null) Resources.Add("SkylineImage", await skyline);
        if (e.Args.Length == 0 || e.Args is ["--mainnet"] or ["--testnet"])
        {
            new ChainWallet(e.Args is not ["--testnet"]).Show();
            return;
        }
        if (e.Args is ["--purchase"])
        {
            // Only acknowledge an invoice after the native wallet accepted it.
            // The reply contains no profile, balance or payment information.
            bool test = Environment.GetEnvironmentVariable("ZEC_DESKTOP_TEST") == "1";
            ChainWallet? wallet = null;
            bool ready = false;
            try
            {
                var invoice = await ReadInvoice(Console.OpenStandardInput());
                wallet = new ChainWallet(true);
                wallet.PrepareCheckout(invoice);
                if (test) wallet.Measure(new Size(1096, 752));
                else wallet.Show();
                ready = true;
            }
            catch (Exception) { }
            try
            {
                using var output = Console.OpenStandardOutput();
                output.WriteByte(ready ? InvoiceTerms.Accepted : InvoiceTerms.Refused);
                output.Flush();
            }
            catch (IOException) { } // Checkout may have closed during startup.
            if (test || !ready)
            {
                wallet?.Close();
                Shutdown(ready ? 0 : 2);
            }
            return;
        }
        if (e.Args is ["--terminal"])
        {
            new Terminal().Show();
            return;
        }
        if (e.Args is ["--lab"])
        {
            var wallet = new Wallet();
            wallet.Show();
            await wallet.Connect();
            return;
        }
        if (e.Args is not (["--smoke"] or ["--probe"] or ["--terminal-test"] or ["--testnet-test"] or ["--mainnet-test"] or ["--mainnet-probe"]) ||
            Environment.GetEnvironmentVariable("ZEC_DESKTOP_TEST") != "1")
        {
            Shutdown(2);
            return;
        }

        // No interactive window or user session is touched by the test suite.
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var dir = Directory.CreateTempSubdirectory("zec-desktop-");
        int result = 0;
        try
        {
            if (e.Args[0] is "--testnet-test" or "--mainnet-test" or "--mainnet-probe")
            {
                Environment.SetEnvironmentVariable("ZEC_TESTNET_HOME", dir.FullName);
                Environment.SetEnvironmentVariable("ZEC_MAINNET_HOME", dir.FullName);
                await ChainWallet.Test(e.Args[0] != "--testnet-test", e.Args[0] == "--mainnet-probe");
            }
            else if (e.Args[0] == "--terminal-test")
            {
                await Terminal.Test();
            }
            else
            {
                Environment.SetEnvironmentVariable("ZEC_LAB_HOME", dir.FullName);
                var wallet = new Wallet();
                try { await wallet.Smoke(e.Args[0] == "--probe"); }
                finally { wallet.Close(); }
            }
        }
        catch (Exception ex)
        {
            File.WriteAllText("desktop-error.log", ex.ToString());
            result = 1;
        }
        finally
        {
            // Only the fresh directory returned by CreateTempSubdirectory is ours.
            if (dir.Parent?.FullName == Path.TrimEndingDirectorySeparator(Path.GetTempPath()) &&
                dir.Name.StartsWith("zec-desktop-", StringComparison.Ordinal))
                dir.Delete(true);
        }
        Shutdown(result);
    }
}
