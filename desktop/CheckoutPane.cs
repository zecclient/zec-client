using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace ZecClient;

// Only the native child surface is embedded. The web session never runs in the wallet process.
internal sealed class CheckoutPane : Grid, IDisposable
{
    sealed class Slot : HwndHost
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern nint CreateWindowEx(int ex, string type, string title, int style, int x, int y,
            int width, int height, nint parent, nint menu, nint instance, nint param);
        [DllImport("user32.dll")]
        static extern bool DestroyWindow(nint window);
        protected override HandleRef BuildWindowCore(HandleRef parent) =>
            new(this, CreateWindowEx(0, "STATIC", "", 0x56000000, 0, 0, 1, 1, parent.Handle, 0, 0, 0));
        protected override void DestroyWindowCore(HandleRef child) => DestroyWindow(child.Handle);
    }

    readonly Slot slot = new();
    readonly Suite suite;
    readonly TextBlock state = new() { Text = "Opening checkout…" };
    readonly Collectible item;
    Process? child;
    bool closed;
    internal readonly TaskCompletionSource<bool> Ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal CheckoutPane(Suite suite, Collectible item)
    {
        if (!item.Available) throw new InvalidDataException();
        this.item = item;
        this.suite = suite;
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(54) });
        RowDefinitions.Add(new RowDefinition());
        var bar = new DockPanel { Margin = new Thickness(8) };
        var close = new Button { Content = "Close checkout", Style = (Style)FindResource("Small") };
        close.Click += (_, _) => suite.EndCheckout();
        DockPanel.SetDock(close, Dock.Right);
        bar.Children.Add(close);
        bar.Children.Add(state);
        Children.Add(bar);
        SetRow(slot,1);
        Children.Add(slot);
        slot.SizeChanged += (_, _) => Send("resize");
        slot.Loaded += (_, _) => { if (child == null && !closed) _ = Run(); };
    }

    void Send(string line)
    {
        try { child?.StandardInput.WriteLine(line); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { Failed(); }
    }

    void Failed()
    {
        suite.main?.WithdrawInvoice(this);
        Ready.TrySetResult(false);
        state.Text = "Checkout closed. Check existing orders before trying again.";
    }

    async Task Run()
    {
        try
        {
            var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "ZecCheckout.exe")) {
                WorkingDirectory = AppContext.BaseDirectory, CreateNoWindow = true,
                UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true
            };
            start.Arguments = FormattableString.Invariant($"--host {slot.Handle} {item.Id} {item.Listing} {item.Ask}");
            child = Process.Start(start) ?? throw new IOException();
            var input = child.StandardOutput;
            while (!closed && await input.ReadLineAsync() is string message)
            {
                if (closed) break;
                if (message == "ready")
                {
                    Send("resize");
                    state.Text = $"Zilk Road   /   {item.Number}   /   Return here with Checkout after reading your memo.";
                    Ready.TrySetResult(true);
                }
                else if (message == "receive" && suite.LocationName == "Checkout")
                    suite.WalletAction("Activity");
                else if (message == "inactive") suite.main?.WithdrawInvoice(this);
                else if (message == "lock") suite.LockAll(this, new RoutedEventArgs());
                else if (message.StartsWith("review ", StringComparison.Ordinal) && message.Length <= 2055)
                {
                    bool accepted;
                    try { accepted = await suite.AcceptInvoice(Encoding.UTF8.GetBytes(message[7..]), this); }
                    catch (Exception) { accepted = false; }
                    if (!closed) Send(accepted ? "accepted" : "refused");
                }
                else break;
            }
        }
        catch (Exception) { }
        finally { if (!closed) Failed(); }
    }

    internal bool Matches(InvoiceTerms terms) =>
        item.Listing == terms.Listing && item.Id == terms.Item && item.Ask == terms.Amount;

    public void Dispose()
    {
        if (closed) return;
        closed = true;
        Ready.TrySetResult(false);
        try { child?.StandardInput.Close(); } catch (IOException) { }
        slot.Dispose();
        child?.Dispose();
    }
}
