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
    readonly Task<BitmapFrame> skyline = Task.Run(() => Image("Skyline"));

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
        return await ValidateInvoice(bytes.AsMemory(0, size));
    }

    internal static async Task<InvoiceTerms> ValidateInvoice(ReadOnlyMemory<byte> data)
    {
        if (data.Length is 0 or > 2048) throw new InvalidDataException();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var invoice = JsonSerializer.Deserialize<InvoiceTerms>(data.Span, new JsonSerializerOptions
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
        Resources.Add("SkylineImage", await skyline);
        if (e.Args.Length == 0 || e.Args is ["--mainnet" or "--testnet" or "--lab" or "--terminal"])
        {
            string page = e.Args.Length == 0 ? "Home" : e.Args[0] switch
            {
                "--testnet" => "Testnet", "--terminal" => "Terminal", "--lab" => "Lab", _ => "Wallet"
            };
            new Suite(page).Show();
            return;
        }
        if (e.Args is not (["--smoke"] or ["--probe"] or ["--terminal-test"] or ["--testnet-test"] or ["--mainnet-test"] or ["--mainnet-probe"] or ["--suite-test"]) ||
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
            if (e.Args[0] == "--suite-test")
            {
                foreach (string key in new[] { "ZEC_LAB_HOME", "ZEC_MAINNET_HOME", "ZEC_TESTNET_HOME" })
                    Environment.SetEnvironmentVariable(key, Path.Combine(dir.FullName, key));
                await Suite.Test();
            }
            else if (e.Args[0] is "--testnet-test" or "--mainnet-test" or "--mainnet-probe")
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
