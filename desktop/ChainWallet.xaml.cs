using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;

namespace ZecClient;

public partial class ChainWallet : System.Windows.Controls.UserControl
{
    readonly bool main;
    string Network => main ? "mainnet" : "testnet";
    string Chain => main ? "main" : "test";
    string Unit => main ? "ZEC" : "TAZ";
    string PublicHost => main ? "lwd.zfnd.org:443" : "testnet.lwd.zfnd.org:443";
    const string Fork = "source disagrees with saved chain";
    CancellationTokenSource? running;
    bool opened, repair, syncing;
    int lockGeneration;
    string ActionName => !opened ? "Create" : repair ? "Repair" : "Sync";

    public ChainWallet(bool mainnet)
    {
        main = mainnet;
        App.LoadBrand();
        InitializeComponent();
        Pass.PasswordChanged += (_, _) => SecretError.Visibility = Visibility.Collapsed;
        Repeat.PasswordChanged += (_, _) => SecretError.Visibility = Visibility.Collapsed;
        WalletNetwork.Text = main ? "Shielded   /   ZEC" : "Testnet   /   TAZ";
        SetupCoin.Model = main ? "Coin" : "Test";
        Badge.Text = main ? "Real ZEC" : "Test coins";
        MinedLabel.Text = main ? "Balance · ZEC" : "MINED   /   TEST COINS";
        ReceiverHint.Text = "Your shielded " + Network + " address.";
        DestinationLabel.Text = "ORCHARD-ONLY ADDRESS   /   " + Network.ToUpperInvariant();
        AmountLabel.Text = "AMOUNT   /   " + Unit;
        ServerName.Text = PublicHost;
        Warning.Text = main ? "Early access · Unaudited software · Use a separate wallet for real ZEC." : "Testnet only. No real ZEC.";
        Notice.Text = "Choose a wallet to continue.";
        WatchSession();
        Profile.TextChanged += (_, _) => { FieldError.Visibility = Visibility.Collapsed; Reset(); Prompt(); };
        ChooseMode(Wallets(main).Length == 0 ? "Create" : "Open");
    }

    bool? compact;
    protected override Size MeasureOverride(Size size)
    {
        bool small = size.Width < 940 || size.Height < 700;
        if (compact != small)
        {
            compact = small;
            WalletHeader.Height = new GridLength(small ? 54 : 78);
            WalletTitle.FontSize = small ? 28 : 36;
            NoticeBox.Margin = new Thickness(0, small ? 3 : 9, 0, small ? 3 : 9);
            ReceiverTitle.Text = (small ? "Receive shielded " : "Receive ") + Unit;
            ReceiverTitle.Margin = new Thickness(0, 0, 0, small ? 9 : 0);
            ReceiverHint.Visibility = small ? Visibility.Collapsed : Visibility.Visible;
            WalletCard.Height = small ? 126 : 170;
            BalanceFigure.Height = small ? 36 : 48;
            BalanceFigure.Margin = small ? new Thickness(0, 3, 0, 2) : new Thickness(0, 16, 0, 9);
            Checkpoint.Padding = small ? new Thickness(18, 10, 14, 10) : new Thickness(24, 20, 24, 20);
            Meter.Width = small ? 82 : 120;
            ScanFigure.Margin = small ? new Thickness(0, 4, 0, 4) : new Thickness(0, 11, 0, 7);
            Origin.Margin = small ? new Thickness(0, 5, 0, 0) : new Thickness(0, 15, 0, 4);
            Account.Padding = small ? new Thickness(18, 16, 18, 12) : new Thickness(28, 24, 28, 24);
            Sources.Padding = small ? new Thickness(18, 14, 18, 14) : new Thickness(24, 20, 24, 20);
            Receipts.Height = small ? 162 : 216;
            SyncArt.Height = small ? 55 : 96;
            SourceArt.Height = small ? 166 : 207;
            FormTitle.FontSize = small ? 25 : 32;
            CardName.FontSize = small ? 22 : 28;
            SourceTitle.FontSize = small ? 19 : 23;
            Nav.Margin = new Thickness(0, 0, 0, small ? 12 : 20);
        }
        return base.MeasureOverride(size);
    }

    void Reset()
    {
        if (opened) ForgetOrder();
        idle.Stop();
        opened = repair = false;
        Pass.Clear();
        Repeat.Clear();
        Total.Text = "—";
        Confirmed.Text = "Unlock to see your balance";
        Latest.Text = "";
        HeightText("No blocks scanned", 0);
        Status.Text = "OFFLINE";
        Origin.Text = "Wallet birthday unavailable";
        Last.Text = "No source contacted";
        Address.Clear();
        ClearPayment();
        Notice.Text = "Choose Open, Create or Restore to continue.";
        Buttons();
    }

    void HeightText(string text, double fraction)
    {
        Scanned.Text = text;
        Progress.Value = fraction;
    }

    void Buttons()
    {
        static Visibility Show(bool yes) => yes ? Visibility.Visible : Visibility.Collapsed;
        WalletTitle.Text = opened ? Profile.Text : main ? "Wallet" : "Testnet wallet";
        WalletTitle.MaxWidth = 330;
        WalletTitle.TextTrimming = TextTrimming.CharacterEllipsis;
        Picker.Visibility = Setup.Visibility = Show(!opened);
        WalletCard.Visibility = Checkpoint.Visibility = Show(opened);
        LockButton.Visibility = Show(opened || running != null);
        GuidePanel.Visibility = Show(!opened && mode != "Create");
        if (consent == null && submission == null) Sources.Visibility = Show(opened || mode == "Create");
        UpdatePayment();
        SourceTitle.Text = opened ? "Refresh balance" : "First sync";
        SourceArt.Visibility = Show(!opened);
        CardName.Text = opened || mode != "Create" || Profile.Text.Length == 0 ? "New wallet" : Profile.Text;
        NextNode.Text = useNode ? "This device" : "One-time public connection";
        SyncArt.Visibility = Show(opened && pendingId == null);
        SourceDetail.Visibility = Show(opened || useNode);
        SourceDetail.Text = useNode ? "Connect to the Zcash server running on this computer." :
            opened ? "Scan for new payments." : "Set up the wallet with one connection. Your keys stay on this device.";
        SwitchSource.Content = useNode ? "Use public server" : "Use my node";
        PublicConnection.Visibility = Show(!useNode);
        LocalConnection.Visibility = Show(useNode);
        Local.Content = opened ? ActionName + " with my node" : "Create with my node";
        Remote.Content = opened ? ActionName + " via public server" : "Create wallet";
        CancelInvoice.IsEnabled = !InReview;
        Picker.IsEnabled = Sources.IsEnabled = BackupButton.IsEnabled = running == null;
        Account.IsEnabled = running == null || syncing;
        ShowSend.IsEnabled = Compose.IsEnabled = running == null;
        Stop.Visibility = running == null ? Visibility.Collapsed : Visibility.Visible;
    }

    void Cancel(object sender, RoutedEventArgs args) => running?.Cancel();
    async void OpenProfile(object sender, RoutedEventArgs args) { if (ValidForm()) await Send("open"); }
    async void UseLocal(object sender, RoutedEventArgs args) { if (ValidForm()) await Send(ActionName.ToLowerInvariant()); }
    async void UsePublic(object sender, RoutedEventArgs args) { if (ValidForm()) await Send(ActionName.ToLowerInvariant(), true); }
    void RequestQr(object sender, RoutedEventArgs e)
    {
        if (!opened || InReview || Window.GetWindow(this) is not Suite suite) return;
        suite.Go("Terminal",4);
        if (suite.LocationName == "Terminal") suite.terminal?.RequestPayment(Address.Text);
    }

    void CopyAddress(object sender, RoutedEventArgs args)
    {
        try
        {
            Clipboard.SetText(Address.Text);
            Notice.Text = $"Copied {Network} address. Clipboard history may retain it.";
        }
        catch (Exception) { Notice.Text = "Clipboard unavailable. Select and copy the address manually."; }
    }

    async void Restore(object sender, RoutedEventArgs args)
    {
        int generation = lockGeneration;
        if (!ValidForm()) return;
        var dialog = new OpenFileDialog { Filter = $"Encrypted {Network} backup|*.age", CheckFileExists = true };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true || generation != lockGeneration) return;
        try
        {
            using var file = dialog.OpenFile();
            if (file.Length is < 1 or > 32768) throw new InvalidDataException();
            var bytes = new byte[file.Length];
            file.ReadExactly(bytes);
            await Send("restore", false, Convert.ToHexString(bytes));
        }
        catch (Exception) { Notice.Text = "Cannot read the selected backup."; }
    }

    async void Save(object sender, RoutedEventArgs args)
    {
        int generation = lockGeneration;
        var dialog = new SaveFileDialog { Filter = $"Encrypted {Network} backup|*.age", FileName = Network + "-" + Profile.Text + ".age" };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true || generation != lockGeneration || !opened) return;
        var data = await Send("export");
        if (data == null) return;
        try
        {
            var bytes = Convert.FromHexString(data);
            using var file = new FileStream(dialog.FileName, FileMode.CreateNew, FileAccess.Write);
            file.Write(bytes);
            file.Flush(true);
            Notice.Text = "Encrypted backup saved. Verify it by restoring to a new profile.";
        }
        catch (Exception) { Notice.Text = "Cannot save here. Choose a new filename in a writable folder."; }
    }

    async Task<JsonElement> Run(byte[] input, bool session, CancellationToken token)
    {
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "zec-wallet.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, WorkingDirectory = AppContext.BaseDirectory
        };
        if (main) start.ArgumentList.Add("--mainnet");
        if (session) start.ArgumentList.Add("--session");
        using var process = Process.Start(start) ?? throw new IOException();
        using var cancel = token.Register(() =>
        {
            try { process.Kill(); } catch (InvalidOperationException) { }
        });
        async Task<JsonElement> Exchange(byte[] data)
        {
            try
            {
                await process.StandardInput.BaseStream.WriteAsync(data, token);
                await process.StandardInput.BaseStream.WriteAsync(new byte[] { 10 }, token);
                await process.StandardInput.BaseStream.FlushAsync(token);
            }
            finally { CryptographicOperations.ZeroMemory(data); }
            var line = await process.StandardOutput.ReadLineAsync(token);
            if (line == null || line.Length > 80000) throw new InvalidDataException();
            return JsonSerializer.Deserialize<JsonElement>(line);
        }
        try
        {
            var reply = await Exchange(input);
            if (session && reply.GetProperty("ok").GetBoolean())
                reply = await Exchange(await Approve(reply.GetProperty("review"), token));
            process.StandardInput.Close();
            await process.WaitForExitAsync(token);
            token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0) throw new InvalidDataException();
            return reply;
        }
        finally
        {
            if (!process.HasExited) process.Kill();
        }
    }

    async Task<string?> Send(string op, bool allow = false, string? backup = null, ulong? amount = null, string? receipt = null)
    {
        if (running != null || (!opened && op is not ("open" or "create" or "restore"))) return null;
        int generation = lockGeneration;
        ushort port = 9067;
        bool network = op is "memo" or "create" or "sync" or "repair" or "broadcast" or "retry";
        if (!allow && network &&
            (!ushort.TryParse(Port.Text, out port) || port < 1024))
        {
            Notice.Text = "Use a local port between 1024 and 65535.";
            return null;
        }
        if (op == "create" && Pass.Password != Repeat.Password)
        {
            Notice.Text = "The two passphrases must match.";
            return null;
        }
        HideSaved();
        using var timer = new CancellationTokenSource(TimeSpan.FromSeconds(op == "review" ? 360 : 55));
        running = timer;
        ObserveInput();
        syncing = opened && (op is "sync" or "repair");
        if (syncing) Status.Text = "SYNCING";
        Buttons();
        Notice.Text = network ? $"Contacting {(allow ? PublicHost : "127.0.0.1:" + port)} for one action…" : "Working offline…";
        try
        {
            var request = JsonSerializer.SerializeToUtf8Bytes(new {
                op, profile = Profile.Text, port, backup, allowOnce = allow ? PublicHost : null,
                password = op is "open" or "create" or "restore" ? Pass.Password : null,
                recipient = op == "review" ? Destination.Text : null, amount,
                purchase = op == "review" && invoice != null ? new {
                    item = invoice.Item, listing = invoice.Listing, expires = invoice.Expires.ToUnixTimeSeconds()
                } : null,
                txid = op is "broadcast" or "retry" ? pendingId : op == "memo" ? receipt : null
            });
            Pass.Clear();
            Repeat.Clear();
            JsonElement reply;
            try { reply = await Run(request, op == "review", timer.Token); }
            finally { CryptographicOperations.ZeroMemory(request); }
            if (generation != lockGeneration) return null;
            if (!reply.GetProperty("ok").GetBoolean())
            {
                var error = reply.GetProperty("error").GetString();
                if (network && op != "memo") repair = error == Fork;
                if (op is "broadcast" or "retry") refresh = true;
                Status.Text = "OFFLINE";
                Notice.Text = repair
                    ? "Chain mismatch. Repair rescans from a recent shared checkpoint. Open reloads the saved view."
                    : error == "local source unavailable"
                    ? "Local server unavailable. Wait and retry, or approve the named public server once. No switch occurred."
                    : error == "profile unavailable" ? "No wallet found with this name. Choose a saved wallet on Home or select Create."
                    : error == "profile already exists" ? "This name is taken. Choose Open to unlock the wallet or use a different name."
                    : "Stopped. " + error + "." + (refresh ? " Open the saved view and sync before another attempt." : "");
                return null;
            }
            if (reply.GetProperty("network").GetString() != Chain ||
                reply.GetProperty("profile").GetString() != Profile.Text.ToLowerInvariant())
                throw new InvalidDataException();
            if (op == "memo")
            {
                DisplayMemo(reply, receipt);
                return null;
            }
            var w = reply.GetProperty("wallet");
            if (op == "export") return reply.GetProperty("backup").GetString();
            opened = true;
            repair = false;
            refresh = false;
            LoadPayment(reply);
            bool blockedOrder = invoice != null && pendingId != null && op != "review";
            if (invoice != null)
            {
                if (pendingId != null || op == "review") ForgetOrder();
                else if (op is "open" or "create" or "restore") FillOrder();
            }
            if (op is "open" or "create" or "restore" && intent.Length > 0 && invoice == null && pendingId == null)
            {
                page = intent == "Send" ? ShowSend : intent == "Activity" ? ShowHistory : ShowReceive;
                intent = "";
            }
            Address.Text = w.GetProperty("address").GetString()!;
            var birth = w.GetProperty("birthday").GetUInt32();
            var scanned = w.GetProperty("scanned").Deserialize<uint?>();
            var tip = w.GetProperty("tip").Deserialize<uint?>();
            Total.Text = scanned.HasValue ? Amount(w.GetProperty("total")) : "Unknown";
            Confirmed.Text = scanned.HasValue && scanned == tip
                ? Amount(w.GetProperty("spendable")) + " available"
                : "Sync to check availability";
            var received = w.GetProperty("lastReceive").Deserialize<uint?>();
            Latest.Text = received.HasValue && scanned >= received
                ? $"Last receipt   {scanned - received + 1:N0} confirmations" : "";
            var last = w.GetProperty("lastSource").GetString();
            Origin.Text = $"First block   {birth:N0}";
            Last.Text = string.IsNullOrEmpty(last) ? "No blocks saved yet" : "Last server   " + last;
            if (scanned is uint h && tip is uint t && t >= h && h >= birth)
                HeightText($"{h:N0} / {t:N0}", (double)(h + 1 - birth) / (t + 1 - birth));
            else HeightText("Ready to scan", 0);
            Status.Text = !network ? "OFFLINE" : scanned == tip ? "AT TIP" : "INCOMPLETE";
            Notice.Text = blockedOrder ? "This wallet has a pending payment. Invoice cleared. Check Checkout before retrying." : op switch
            {
                "restore" => "Address restored offline. Sync from the wallet birthday to rebuild balances.",
                "create" => "Save your encrypted backup. Verify recovery before using this address.",
                "review" => "Signed and saved locally. Check the details before choosing a server to broadcast.",
                "broadcast" or "retry" => "Transaction submitted. Sync to check for confirmation.",
                "open" or "status" => "Saved balance. Sync to check for new payments.",
                _ => $"{reply.GetProperty("blocks").GetUInt32()} blocks scanned via {reply.GetProperty("source").GetString()}. " +
                    (scanned == tip ? "Session closed." : "Sync again to continue.")
            };
        }
        catch (Exception) when (generation != lockGeneration) { return null; }
        catch (OperationCanceledException) when (op == "review" && consent?.Task.IsCanceled == true && !timer.IsCancellationRequested)
        {
            Notice.Text = "Review cancelled. Nothing was signed.";
        }
        catch (TimeoutException) when (op == "review" && consent?.Task.IsCompleted == false)
        {
            Notice.Text = "Review expired. Review the payment again to sign.";
        }
        catch (OperationCanceledException) { refresh = true; Status.Text = "OFFLINE"; Notice.Text = "Stopped. Unlock the wallet again to check the last saved state."; }
        catch (Exception) { refresh = true; Status.Text = "OFFLINE"; Notice.Text = "Wallet worker stopped. Reopen the wallet to check saved state."; }
        finally
        {
            HideReview();
            syncing = false;
            running = null;
            if (!opened) idle.Stop();
            if (generation != lockGeneration && !opened) ChooseMode("Open");
            Buttons();
            (Window.GetWindow(this) as Suite)?.WalletChanged();
        }
        return null;
    }
}
