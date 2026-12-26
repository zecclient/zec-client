using System;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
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
            if (args.Length != 5 || args[0] != "--host" || !nint.TryParse(args[1], out nint parent) ||
                parent == 0 || !Console.IsInputRedirected || !Console.IsOutputRedirected) return 2;
            var listing = Listing.Parse(args[2..]);
            using var instance = new Mutex(true, @"Local\ZecClient.Checkout", out bool first);
            if (!first) return 2;
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            using var surface = new HwndSource(new HwndSourceParameters("ZEC Client Checkout") {
                ParentWindow = parent, WindowStyle = 0x56000000, Width = 1, Height = 1
            });
            var view = new CheckoutWindow(listing);
            surface.SizeToContent = SizeToContent.Manual;
            surface.RootVisual = view;
            view.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.L && Keyboard.Modifiers == ModifierKeys.Control)
                {
                    e.Handled = true;
                    Console.WriteLine("lock");
                }
            };
            app.Startup += async (_, _) =>
            {
                try
                {
                    Console.WriteLine("ready");
                    while (await Task.Run(Console.ReadLine) is string line)
                    {
                        if (line == "resize" && GetClientRect(parent, out var r))
                            SetWindowPos(surface.Handle, 0, 0, 0, r.Right, r.Bottom, 0x14);
                        else if (line is "accepted" or "refused") view.Reply(line == "accepted");
                        else break;
                    }
                }
                finally { view.Close(); app.Shutdown(); }
            };
            return app.Run();
        }
        catch (Exception) { return 1; }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")]
    static extern bool GetClientRect(nint window, out Rect rect);
    [DllImport("user32.dll")]
    static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
}
