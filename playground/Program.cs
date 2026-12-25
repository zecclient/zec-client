using System.Diagnostics;
using System.Text.Json;
using System.Windows;

namespace ZecPlayground;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        bool check = args is ["--check"];
        if (!check && args.Length != 0) return 2;
        try
        {
            var watch = Stopwatch.StartNew();
            using var tools = new CompilerSet();
            var app = new Application();
            var editor = new Editor(tools);
            if (!check) return app.Run(editor);
            editor.ShowInTaskbar = false;
            editor.ShowActivated = false;
            editor.Opacity = 0;
            editor.ContentRendered += async (_, _) =>
            {
                try
                {
                    long ready = watch.ElapsedMilliseconds;
                    Console.WriteLine("ready");
                    var metrics = await Task.Run(() => Checks.Run(tools));
                    await editor.Exercise();
                    metrics["ready_ms"] = ready;
                    metrics["ui_peak_bytes"] = Process.GetCurrentProcess().PeakWorkingSet64;
                    Console.WriteLine(JsonSerializer.Serialize(metrics));
                    app.Shutdown(0);
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine(ex);
                    app.Shutdown(1);
                }
            };
            return app.Run(editor);
        }
        catch (Exception ex)
        {
            if (check) Console.Error.WriteLine(ex);
            else MessageBox.Show("The local compiler files are missing or inaccessible. Rebuild the playground.",
                "Proof playground", MessageBoxButton.OK, MessageBoxImage.Error);
            return 1;
        }
    }
}
