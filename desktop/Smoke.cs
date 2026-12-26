using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ZecClient;

public partial class Wallet
{
    void Capture(string name) => Capture(this, name);

    internal static void Capture(FrameworkElement window, string name, int width = 1096, int height = 752)
    {
        var surface = window is Window outer ? (FrameworkElement)outer.Content : window;
        var size = new Size(width, height);
        surface.Measure(size);
        surface.Arrange(new Rect(size));
        surface.UpdateLayout();
        var bmp = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
        var picture = new DrawingVisual();
        using (var ctx = picture.RenderOpen())
        {
            ctx.DrawRectangle((Brush)window.FindResource("Ink"),null,new Rect(size));
            if (window is not Window) ctx.DrawRectangle((Brush)window.FindResource("Haze"),null,new Rect(size));
            // Keep the measured viewport when the control has no parent window.
            var brush = new VisualBrush {
                AutoLayoutContent = false, Visual = surface,
                ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(size)
            };
            ctx.DrawRectangle(brush, null, new Rect(size));
        }
        bmp.Render(picture);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bmp));
        using var f = File.Create(name + ".png");
        png.Save(f);
    }

    internal async Task Smoke(bool probe)
    {
        void Require(bool condition, string what)
        {
            if (!condition) throw new InvalidOperationException(what + " / " + state + " / " + Message.Text);
        }
        await Connect();
        Require(state == "ready" && Balance.Text == "0.03000000", "first launch");
        if (probe)
        {
            var surface = (FrameworkElement)Content;
            surface.Measure(new Size(1096, 752));
            surface.Arrange(new Rect(0, 0, 1096, 752));
            surface.UpdateLayout();
            File.WriteAllText("desktop-pass.txt", "ready");
            return;
        }
        Capture("ready");
        Amount.Text = "0.031";
        await Primary();
        Require(state == "ready" && Message.Text.Length > 0, "bad amount");
        Amount.Text = "0.02";
        await Primary();
        Require(state == "review" && Fee.Text == "0.00002000 ZEC", "review");
        Capture("review");
        await Send("cancel");
        Require(state == "ready", "cancel");
        await Primary();
        var id = reviewId;
        var tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        int ticks = 0;
        var heartbeat = Stopwatch.StartNew();
        long stall = 0;
        tick.Tick += (_, _) => { ticks++; stall = Math.Max(stall, heartbeat.ElapsedMilliseconds); heartbeat.Restart(); };
        tick.Start();
        await Primary();
        tick.Stop();
        stall = Math.Max(stall, heartbeat.ElapsedMilliseconds);
        Require(stall < 500 && ticks > 5 && state == "pending" && id == Txid.Text, "responsive proof");
        Capture("pending");
        await Send("outage");
        Require(!Action.IsEnabled && source == "Waiting", "pause");
        Capture("offline");
        await Send("allow lab-light");
        Require(state == "pending" && source == "Light" && id == Txid.Text, "light approval");
        await Send("local");
        await Primary();
        Require(state == "confirmed" && Bob.Text == "0.02000000 ZEC", "confirm");
        Capture("confirmed");
        await Send("rescan");
        await Send("rollback");
        Require(state == "pending" && id == Txid.Text, "roll back");
        await Send("new");
        Require(session == 2 && state == "ready", "new session");
        await Send("open 1");
        Require(session == 1 && state == "pending" && id == Txid.Text, "reopen");
        File.WriteAllText("desktop-pass.txt", $"{ticks} {stall}");
    }
}
