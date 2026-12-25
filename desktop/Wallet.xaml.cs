using System;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ZecClient;

public partial class Wallet : Window
{
    const string Privacy = "The lab stays offline. Testnet and Terminal open separately.";
    void LaunchTestnet(object sender, RoutedEventArgs args) => Launch("--testnet");
    void LaunchTerminal(object sender, RoutedEventArgs args) => Launch("--terminal");
    void Launch(string mode)
    {
        try
        {
            var exe = Path.Combine(AppContext.BaseDirectory, "ZecClient.exe");
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, mode)
            { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory })?.Dispose();
        }
        catch (Exception) { Foot.Text = "Could not open the window. The lab is still offline."; }
    }
    readonly Engine engine = new();
    readonly Task<JsonElement> initial;
    string state = "starting", source = "Local", recipient = "", reviewId = "";
    string lastId = "", metrics = "";
    long session;
    bool busy, signing, closed;
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public Wallet()
    {
        // Let the offline worker restore its session while WPF builds the lab.
        initial = OpenLab();
        try
        {
            InitializeComponent();
            Surface.IsEnabled = false;
            MaxHeight = SystemParameters.WorkArea.Height;
        }
        catch
        {
            engine.Dispose();
            throw;
        }
    }

    async Task<JsonElement> OpenLab()
    {
        engine.Open();
        return await Task.Run(() => engine.Run("status", _ => throw new InvalidDataException()))
            .ConfigureAwait(false);
    }

    internal Task Connect() => Send("status", initial);

    protected override void OnClosing(CancelEventArgs e)
    {
        if (signing)
        {
            Foot.Text = "Finishing the transfer. Close the window after it has been saved.";
            e.Cancel = true;
        }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        closed = true;
        engine.Dispose();
        base.OnClosed(e);
    }

    static Visibility ShowIf(bool yes) => yes ? Visibility.Visible : Visibility.Collapsed;
    static string Value(JsonElement obj, string field) => obj.GetProperty(field).GetString()!;
    static long Number(JsonElement obj, string field) => obj.GetProperty(field).GetInt64();
    static string Zec(long zats) => (zats / 100000000m).ToString("0.00000000", Inv);
    static string Format(JsonElement obj, string field) => Zec(Number(obj, field)) + " ZEC";

    void Unavailable()
    {
        if (closed) return;
        state = "unavailable";
        Balance.Text = "Unavailable";
        Reserved.Text = "Lab engine offline";
        SourceName.Text = "Disconnected";
        SourceInfo.Text = "Close any other lab window and reopen this app.";
        Message.Text = "Cannot open the local lab. Check that zec-lab.exe is beside this app.";
        Surface.IsEnabled = false;
        engine.Dispose();
    }

    async Task Send(string command, Task<JsonElement>? startup = null)
    {
        if (busy || closed || state == "unavailable") return;
        busy = true;
        signing = command.StartsWith("approve ", StringComparison.Ordinal);
        Surface.IsEnabled = false;
        Foot.Text = Privacy;
        Message.Text = "";
        try
        {
            var result = await (startup ?? engine.Run(command, Progress));
            if (closed) return;
            switch (Value(result, "event"))
            {
                case "status": Apply(result); break;
                case "review": Review(result); break;
                case "error":
                    var reason = Value(result, "reason");
                    if (reason == "Journal(Busy)") { Unavailable(); return; }
                    if (reason.StartsWith("Journal(", StringComparison.Ordinal) ||
                        reason == "InvalidBlock" || reason == "Storage" || state == "starting")
                        Damaged(reason);
                    else
                    {
                        var fallback = await engine.Run("status", Progress);
                        if (Value(fallback, "event") == "status") Apply(fallback);
                        else Damaged(Value(fallback, "reason"));
                        Message.Text = reason switch
                        {
                            "Payment(Funding)" => "Leave enough for the fee and at least one zatoshi of change.",
                            "Payment(Fee)" => "The network fee is above the approved cap.",
                            "Source(Offline)" => "Choose a source before continuing.",
                            "Source(Fork)" or "Source(Behind)" => "The source disagrees with the saved checkpoint.",
                            "Stale" or "MissingReview" => "Review the payment again before signing.",
                            _ => "The request was rejected. Check your amount and try again."
                        };
                    }
                    break;
                default: throw new IOException();
            }
            if (command == "rescan" && Message.Text == "") Foot.Text = "Rescan complete. Balances match the saved lab data.";
            if (command == "rollback" && Message.Text == "") Foot.Text = "Block removed. The original transaction is still pending.";
        }
        catch (Exception) { if (!closed) Unavailable(); }
        finally
        {
            busy = false;
            signing = false;
            Surface.IsEnabled = state != "unavailable";
        }
    }

    void Damaged(string reason)
    {
        state = "damaged";
        Balance.Text = "Locked";
        Reserved.Text = "This session cannot spend.";
        Heading.Text = "Session unavailable";
        Message.Text = reason == "Journal(Interrupted)" ? "The last transfer stopped after its input was reserved."
            : "Saved data could not be verified. The original files are untouched.";
        Form.Visibility = Summary.Visibility = Back.Visibility = Visibility.Collapsed;
        SourceButton.IsEnabled = Rescan.IsEnabled = Reorg.IsEnabled = Reconnect.IsEnabled = false;
        Action.IsEnabled = true;
        Action.Content = "Start a new session";
        EventTitle.Text = "Recovery required";
        EventInfo.Text = "Start a separate lab without spending the reserved note again.";
        Bob.Text = "Unavailable";
        State.Text = "LOCKED";
        IdGroup.Visibility = Steps.Visibility = Visibility.Collapsed;
        Timings.Text = "";
        SourceName.Text = "Paused";
        SourceInfo.Text = "No network activity";
        Indicator.Fill = Brushes.Salmon;
    }

    void Progress(string stage)
    {
        string text = stage switch
        {
            "Signing" => "Signing transaction",
            "PreparingKey" => "Preparing proving key",
            "Proving" => "Creating Ironwood proof",
            "Verifying" => "Verifying transaction",
            "Saving" => "Saving transaction",
            _ => "Working locally"
        };
        Foot.Text = text + "…";
        Action.Content = text + "…";
        State.Text = "IN PROGRESS";
        EventTitle.Text = text;
    }

    void Apply(JsonElement obj)
    {
        reviewId = "";
        var id = Number(obj, "session");
        if (session != id) { Amount.Text = "0.02"; metrics = ""; lastId = ""; }
        session = id;
        Sessions.Content = $"Session {id:00}   ▾";
        state = Value(obj, "state");
        source = Value(obj, "source");
        bool ready = state == "ready", confirmed = state == "confirmed", waiting = source == "Waiting";
        recipient = Value(obj, "recipient");
        Address.Text = recipient[..13] + "…" + recipient[^10..];
        Address.ToolTip = recipient;
        Balance.Text = Zec(Number(obj, "alice"));
        Bob.Text = Format(obj, "bob");
        Reserved.Text = Number(obj, "reserved") > 0 ? Format(obj, "reserved") + " reserved" : "Shielded test balance";
        SourceName.Text = source switch { "Light" => "lab-light", "Waiting" => "Local node offline", _ => "Local node" };
        SourceInfo.Text = waiting ? "Paused. Wait here or approve the simulator." :
            $"Block {Number(obj, "height"):N0}    /    " + (source == "Light" ? "One outage only" : "Local fixture");
        Indicator.Fill = waiting ? Brushes.Salmon : source == "Light" ? Brushes.Gold : Brushes.LightGreen;
        SourceButton.Content = waiting ? "Allow lab-light" : source == "Light" ? "Return to local" : "Simulate an outage";
        Reconnect.Visibility = ShowIf(waiting);
        SourceButton.IsEnabled = Reconnect.IsEnabled = true;
        State.Text = state.ToUpperInvariant();
        Form.Visibility = Steps.Visibility = ShowIf(ready);
        Summary.Visibility = IdGroup.Visibility = ShowIf(!ready);
        Back.Visibility = Visibility.Collapsed;
        Heading.Text = ready ? "Shielded payment" : confirmed ? "Transfer confirmed" : "Awaiting confirmation";
        Action.Content = ready ? "Review payment    →" : confirmed ? "Start a new session" : "Simulate confirmation";
        Amount.IsEnabled = Action.IsEnabled = Rescan.IsEnabled = Reorg.IsEnabled = !waiting;
        Reorg.Visibility = ShowIf(confirmed);
        EventTitle.Text = ready ? "Test funds loaded" : confirmed ? "Payment received" : "Transaction saved";
        EventInfo.Text = ready ? "Alice has one shielded note. Send some ZEC to Bob to try a private transfer." :
            confirmed ? "Bob’s note and Alice’s change were decrypted locally." : "The input is reserved. Nothing was broadcast.";
        if (!ready)
        {
            var item = obj.GetProperty("transfer");
            ShowAmounts(item);
            SummaryAddress.Text = "Bob   /   " + recipient;
            Explain.Text = confirmed ? "This block is simulated. Roll it back to test recovery." : "Confirm this payment in the lab to scan both shielded notes.";
            if (lastId != Txid.Text) metrics = "";
            lastId = Txid.Text;
            if (obj.GetProperty("metrics") is { ValueKind: JsonValueKind.Object } timing)
                metrics = $"Signed in {Number(timing, "sign_us") / 1000.0:F1} ms    /    Proof in {Number(timing, "prove_us") / 1e6:F2} s";
        }
        Timings.Text = metrics;
        if (waiting) Foot.Text = "No fallback selected. Restoring local access keeps the same transaction and balances.";
        if (source == "Light") Foot.Text = "Simulated light source approved for this outage. Restarting returns to local mode.";
    }

    void ShowAmounts(JsonElement item)
    {
        Payment.Text = Format(item, "amount");
        Change.Text = Format(item, "change");
        Fee.Text = Format(item, "fee");
        Txid.Text = Value(item, "txid");
    }

    void Review(JsonElement item)
    {
        state = "review";
        reviewId = Value(item, "txid");
        Heading.Text = "Review payment";
        Form.Visibility = Steps.Visibility = Visibility.Collapsed;
        IdGroup.Visibility = Summary.Visibility = Back.Visibility = Visibility.Visible;
        Rescan.IsEnabled = SourceButton.IsEnabled = false;
        ShowAmounts(item);
        SummaryAddress.Text = "Bob   /   " + Value(item, "recipient");
        Explain.Text = $"Expires at block {Number(item, "expiry"):N0}. Check the address and fee before signing.";
        Action.Content = "Sign and prove locally";
        EventTitle.Text = "Approval required";
        EventInfo.Text = "Both outputs match the request. The fee is within the cap.";
        State.Text = "REVIEW";
    }

    async Task Primary()
    {
        switch (state)
        {
            case "ready":
                if (!Regex.IsMatch(Amount.Text, @"\A[0-9]{1,8}(\.[0-9]{1,8})?\z") ||
                    !decimal.TryParse(Amount.Text, NumberStyles.AllowDecimalPoint, Inv, out var v) || v <= 0)
                { Message.Text = "Enter a positive ZEC amount with up to eight decimal places."; return; }
                await Send("review " + Amount.Text);
                break;
            case "review": await Send("approve " + reviewId); break;
            case "pending": await Send("confirm"); break;
            case "confirmed": case "damaged": await Send("new"); break;
        }
    }

    async void Act(object sender, RoutedEventArgs args) => await Primary();
    async void NewSession(object sender, RoutedEventArgs args) => await Send("new");
    async void CancelReview(object sender, RoutedEventArgs args) => await Send("cancel");
    async void DoRescan(object sender, RoutedEventArgs args) => await Send("rescan");
    async void Rollback(object sender, RoutedEventArgs args) => await Send("rollback");
    async void ReturnLocal(object sender, RoutedEventArgs args) => await Send("local");
    async void SourceAction(object sender, RoutedEventArgs args) => await Send(source switch
    {
        "Waiting" => "allow lab-light",
        "Light" => "local",
        _ => "outage"
    });

    void ChooseSession(object sender, RoutedEventArgs args)
    {
        string path = Environment.GetEnvironmentVariable("ZEC_LAB_HOME") ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ZecClient", "Regtest");
        var menu = new ContextMenu { PlacementTarget = Sessions, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        try
        {
            var ids = new System.Collections.Generic.List<long>();
            foreach (var dir in Directory.EnumerateDirectories(path))
                if (long.TryParse(Path.GetFileName(dir), out var id) && id > 0) ids.Add(id);
            ids.Sort();
            foreach (var id in ids)
            {
                var item = new MenuItem { Header = $"Session {id:00}", IsChecked = id == session, IsEnabled = id != session };
                item.Click += async (_, _) => await Send("open " + id.ToString(Inv));
                menu.Items.Add(item);
            }
            menu.IsOpen = true;
        }
        catch (Exception) { Foot.Text = "Session list unavailable."; }
    }
    void Copy(string value)
    {
        try { Clipboard.SetText(value); Foot.Text = "Copied test data to the clipboard."; }
        catch (Exception) { Foot.Text = "The clipboard is busy. Try again."; }
    }
    void CopyRecipient(object sender, RoutedEventArgs args) => Copy(recipient);
    void CopyId(object sender, RoutedEventArgs args) => Copy(Txid.Text);
    void OnEdit(object sender, TextChangedEventArgs args) { if (IsLoaded) Message.Text = ""; }
    async void AmountKey(object sender, KeyEventArgs args)
    {
        if (args.Key == Key.Enter && state == "ready" && !busy) { args.Handled = true; await Primary(); }
    }
}
