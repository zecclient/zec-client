using System;
using System.IO;
using System.Windows;

namespace ZecClient;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args is ["--testnet"])
        {
            new Testnet().Show();
            return;
        }
        if (e.Args is ["--terminal"])
        {
            new Terminal().Show();
            return;
        }
        if (e.Args.Length == 0)
        {
            var wallet = new Wallet();
            wallet.Show();
            await wallet.Connect();
            return;
        }
        if (e.Args.Length != 1 || (e.Args[0] != "--smoke" && e.Args[0] != "--probe" && e.Args[0] != "--terminal-test" && e.Args[0] != "--testnet-test") ||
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
            if (e.Args[0] == "--testnet-test")
            {
                Environment.SetEnvironmentVariable("ZEC_TESTNET_HOME", dir.FullName);
                await Testnet.Test();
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
