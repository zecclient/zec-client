using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ZecPlayground;

public partial class Editor : Window
{
    private readonly CompilerSet tools;
    private readonly Input[] drafts = [Input.Example(true), Input.Example(false)];
    private readonly TextBlock[] results;
    private readonly CancellationTokenRegistration registration;
    private CancellationTokenSource? job;
    private bool lean = true, loading = true, closing;
    private int revision;

    internal Editor(CompilerSet compilers)
    {
        InitializeComponent();
        tools = compilers;
        results = [Built, Tested, Proved];
        registration = tools.Changed.Register(() => Dispatcher.InvokeAsync(() => {
            Invalidate();
            Actions.IsEnabled = false;
            Status.Text = "Toolchain changed. Close and rebuild the playground.";
        }));
        Closed += (_, _) => registration.Dispose();
        ShowDraft(drafts[0]);
    }

    private Input Current() => new(lean, Source.Text.ReplaceLineEndings("\n"), Symbol.Text.Trim(), Cases.Text.ReplaceLineEndings("\n"));

    private void ShowDraft(Input input)
    {
        loading = true;
        lean = input.Lean;
        foreach (var button in new[] { Lean, Rattle })
        {
            bool active = (button == Lean) == lean;
            button.Background = active ? (Brush)FindResource("Gold") : new SolidColorBrush(Color.FromRgb(40, 43, 49));
            button.Foreground = active ? Brushes.Black : Brushes.WhiteSmoke;
        }
        FileLabel.Text = lean ? "SOURCE   /   Model.lean" : "SOURCE   /   model.rt";
        Version.Text = lean ? "Lean 4.37.0   /   Init + Std" : "Rattle 0.4.0   /   Z3 5.1.0";
        SymbolLabel.Text = lean ? "Theorem to inspect" : "Function to test";
        Rows.Visibility = lean ? Visibility.Collapsed : Visibility.Visible;
        Source.Text = input.Source;
        Cases.Text = input.Cases;
        Symbol.Text = input.Symbol;
        Source.ScrollToHome();
        loading = false;
        Invalidate();
        foreach (var label in results) label.Text = "Not run";
        Log.Text = lean
            ? "Build checks your source. Run tests calls main with the payment fixture available at fixtures/payments.txt.\n\nInspect proof lists the named theorem's axioms. Check these dependencies yourself."
            : "Build requires proof checks and rejects unproved call sites.\n\nRun tests checks concrete u64 rows as source contracts. Inspect proof lists obligations for the full source. Compiled programs are never executed.";
        Status.Text = tools.Changed.IsCancellationRequested ? "Toolchain changed. Rebuild required."
            : "Local session   /   Edits stay in memory until you run a check.";
    }

    private void Switch(object sender, RoutedEventArgs e)
    {
        if ((sender == Lean) == lean) return;
        drafts[lean ? 0 : 1] = Current();
        ShowDraft(drafts[lean ? 1 : 0]);
    }

    private void Reset(object sender, RoutedEventArgs e)
    {
        if (Current() != Input.Example(lean) && (Source.Text.Length > 0 || Cases.Text.Length > 0) &&
            MessageBox.Show(this, "Replace this draft?", "Proof playground",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        ShowDraft(sender == Blank ? new(lean, "", "", "") : Input.Example(lean));
    }

    private void Invalidate()
    {
        ++revision;
        job?.Cancel();
        foreach (var label in results)
        {
            if (label.Text != "Not run") label.Text = "Stale";
            label.Foreground = (Brush)FindResource("Muted");
        }
        LogLabel.Text = "DIAGNOSTICS";
        Log.Clear();
    }

    private void Edited(object sender, TextChangedEventArgs e)
    {
        if (loading) return;
        Invalidate();
        if (!tools.Changed.IsCancellationRequested) Status.Text = "Edited   /   Run a check to refresh diagnostics.";
    }

    private void Stop(object sender, RoutedEventArgs e) => job?.Cancel();

    protected override void OnClosing(CancelEventArgs e)
    {
        if (job != null)
        {
            closing = true;
            e.Cancel = true;
            job.Cancel();
        }
        base.OnClosing(e);
    }

    private async void Run(object sender, RoutedEventArgs e) =>
        await Execute(sender == Compile ? Check.Build : sender == Tests ? Check.Test : Check.Proof);

    private async Task Execute(Check check)
    {
        if (job != null || tools.Changed.IsCancellationRequested) return;
        var input = Current();
        int started = revision;
        using var stop = new CancellationTokenSource();
        job = stop;
        Actions.IsEnabled = false;
        Cancel.IsEnabled = true;
        var label = results[(int)check];
        label.Text = "Running";
        label.Foreground = (Brush)FindResource("Gold");
        LogLabel.Text = "DIAGNOSTICS   /   " + check.ToString().ToUpperInvariant();
        Log.Clear();
        try
        {
            if (!tools.Verified)
            {
                Status.Text = "Checking compiler files for this session...";
                await Task.Run(() => tools.Verify(stop.Token));
            }
            Status.Text = "Running in a temporary Windows AppContainer...";
            var timer = Stopwatch.StartNew();
            var result = await Task.Run(() => Runner.Execute(tools, input, check, stop.Token));
            stop.Token.ThrowIfCancellationRequested();
            if (revision != started || tools.Changed.IsCancellationRequested) return;
            bool ok = result.Code == 0;
            string outcome = !ok ? "Failed" : check == Check.Proof ? "Reported" : "Completed";
            label.Text = $"{outcome}   {timer.ElapsedMilliseconds:N0} ms";
            label.Foreground = !ok ? Brushes.Salmon : check == Check.Proof ? (Brush)FindResource("Gold") : Brushes.LightGreen;
            Log.Text = string.IsNullOrWhiteSpace(result.Output) ? $"Exit code {result.Code}. No output." : result.Output;
            Log.ScrollToHome();
            Status.Text = $"Exit {result.Code}   /   {result.PeakBytes / 1048576.0:N1} MiB peak commit   /   Local session";
        }
        catch (Exception ex)
        {
            if (revision == started && !tools.Changed.IsCancellationRequested)
            {
                bool cancelled = ex is OperationCanceledException;
                label.Text = cancelled ? "Cancelled" : "Stopped";
                label.Foreground = (Brush)FindResource("Muted");
                Log.Text = cancelled ? "Cancelled." : ex.Message;
                Status.Text = "No result for this check.";
            }
        }
        finally
        {
            job = null;
            Actions.IsEnabled = !tools.Changed.IsCancellationRequested;
            Cancel.IsEnabled = false;
            if (closing) Close();
        }
    }

    internal async Task Exercise()
    {
        Checks.Require(Lean.IsVisible && Proof.ActualWidth > 100 && Source.ActualHeight > 200, "Layout");
        Switch(Rattle, new RoutedEventArgs());
        await Execute(Check.Test);
        Checks.Require(Tested.Text.StartsWith("Completed") && Log.Text.Contains("playground_case_3"), "Rattle editor");
        Cases.Text += "\n1 0 0 0 = 0";
        Checks.Require(Tested.Text == "Stale" && Log.Text == "", "Changed examples");
        Switch(Lean, new RoutedEventArgs());
        await Execute(Check.Build);
        await Execute(Check.Test);
        Checks.Require(Built.Text.StartsWith("Completed") && Tested.Text.StartsWith("Completed") &&
            Log.Text.Contains("15 payment cases matched"), "Lean build and test");
        await Execute(Check.Proof);
        Checks.Require(Proved.Text.StartsWith("Reported") && Log.Text.Contains("'conserved' depends"), "Lean editor");
        if (Environment.GetEnvironmentVariable("ZEC_PLAYGROUND_PREVIEW") == "1")
        {
            UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)CanvasRoot.ActualWidth, (int)CanvasRoot.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(CanvasRoot);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var target = File.Open("preview.png", FileMode.CreateNew);
            encoder.Save(target);
        }
        Symbol.Text = "different";
        Checks.Require(Proved.Text == "Stale" && Log.Text == "", "Changed theorem");
        var pending = Execute(Check.Build);
        Source.Text = "";
        await pending;
        Checks.Require(Built.Text == "Stale" && Log.Text == "", "Superseded result");
        Switch(Rattle, new RoutedEventArgs());
        Checks.Require(Cases.Text.EndsWith("1 0 0 0 = 0"), "Draft recovery");
        Width = MinWidth;
        Height = MinHeight;
        UpdateLayout();
        Checks.Require(Proof.ActualWidth > 100 && Source.ActualHeight > 140 && Cases.IsVisible, "Compact editor");
    }
}
