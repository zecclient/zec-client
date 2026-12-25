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

public partial class Testnet : Window
{
    const string PublicHost = "testnet.lwd.zfnd.org:443";
    const string Fork = "source disagrees with saved chain";
    CancellationTokenSource? running;
    bool opened, repair;
    string ActionName => !opened ? "Create" : repair ? "Repair" : "Sync";

    public Testnet()
    {
        InitializeComponent();
        Closed += (_, _) => running?.Cancel();
        Profile.TextChanged += (_, _) => Reset();
    }

    void Reset()
    {
        opened = repair = false;
        Pass.Clear();
        Repeat.Clear();
        Total.Text = "—";
        Confirmed.Text = "Open or create a profile";
        Latest.Text = "";
        HeightText("No blocks scanned", 0);
        Status.Text = "OFFLINE";
        Origin.Text = "Wallet birthday unavailable";
        Last.Text = "No source contacted";
        Address.Clear();
        Notice.Text = "Open an existing profile or enter a new name to create or restore.";
        Buttons();
    }

    void HeightText(string text, double fraction)
    {
        Scanned.Text = text;
        Progress.Value = fraction;
    }

    void Buttons()
    {
        Setup.Visibility = opened ? Visibility.Collapsed : Visibility.Visible;
        Receive.Visibility = opened ? Visibility.Visible : Visibility.Collapsed;
        Local.Content = ActionName + " locally";
        Remote.Content = ActionName + " via public server once";
        Picker.IsEnabled = Account.IsEnabled = Sources.IsEnabled = running == null;
        Stop.Visibility = running == null ? Visibility.Collapsed : Visibility.Visible;
    }

    void NewProfile(object sender, RoutedEventArgs args)
    {
        Profile.Clear();
        Reset();
        Profile.Focus();
    }

    void Cancel(object sender, RoutedEventArgs args) => running?.Cancel();
    async void OpenProfile(object sender, RoutedEventArgs args) => await Send("status");
    async void UseLocal(object sender, RoutedEventArgs args) => await Send(ActionName.ToLowerInvariant());
    async void UsePublic(object sender, RoutedEventArgs args) => await Send(ActionName.ToLowerInvariant(), true);
    void CopyAddress(object sender, RoutedEventArgs args)
    {
        try
        {
            Clipboard.SetText(Address.Text);
            Notice.Text = "Copied testnet address. Clipboard history may retain it.";
        }
        catch (Exception) { Notice.Text = "Clipboard unavailable. Select and copy the address manually."; }
    }

    async void Restore(object sender, RoutedEventArgs args)
    {
        var dialog = new OpenFileDialog { Filter = "Encrypted testnet backup|*.age", CheckFileExists = true };
        if (dialog.ShowDialog(this) != true) return;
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
        var dialog = new SaveFileDialog { Filter = "Encrypted testnet backup|*.age", FileName = "testnet-" + Profile.Text + ".age" };
        if (dialog.ShowDialog(this) != true) return;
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

    static async Task<JsonElement> Run(byte[] input, CancellationToken token)
    {
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "zec-testnet.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardOutput = true, WorkingDirectory = AppContext.BaseDirectory
        };
        using var process = Process.Start(start) ?? throw new IOException();
        using var cancel = token.Register(() =>
        {
            try { process.Kill(); } catch (InvalidOperationException) { }
        });
        try
        {
            await process.StandardInput.BaseStream.WriteAsync(input, token);
            process.StandardInput.Close();
        }
        finally { CryptographicOperations.ZeroMemory(input); }
        var output = await process.StandardOutput.ReadToEndAsync(token);
        await process.WaitForExitAsync(token);
        token.ThrowIfCancellationRequested();
        if (process.ExitCode != 0 || output.Length > 80000) throw new InvalidDataException();
        return JsonSerializer.Deserialize<JsonElement>(output);
    }

    async Task<string?> Send(string op, bool allow = false, string? backup = null)
    {
        if (running != null) return null;
        ushort port = 9067;
        if (!allow && op is "create" or "sync" or "repair" &&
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
        using var timer = new CancellationTokenSource(TimeSpan.FromSeconds(55));
        running = timer;
        Buttons();
        bool network = op is "create" or "sync" or "repair";
        Notice.Text = network ? $"Contacting {(allow ? PublicHost : "127.0.0.1:" + port)} for one action…" : "Working offline…";
        try
        {
            var request = JsonSerializer.SerializeToUtf8Bytes(new {
                op, profile = Profile.Text, port, backup, allowOnce = allow ? PublicHost : null,
                password = op is "create" or "restore" ? Pass.Password : null
            });
            Pass.Clear();
            Repeat.Clear();
            var reply = await Run(request, timer.Token);
            if (!reply.GetProperty("ok").GetBoolean())
            {
                var error = reply.GetProperty("error").GetString();
                repair = error == Fork;
                Status.Text = "OFFLINE";
                Notice.Text = repair
                    ? "Chain mismatch. Repair rescans from a recent shared checkpoint. Open reloads the saved view."
                    : error == "local source unavailable"
                    ? "Local server unavailable. Wait and retry, or approve the named public server once. No switch occurred."
                    : "Stopped. " + error + ".";
                return null;
            }
            var w = reply.GetProperty("wallet");
            if (op == "export") return reply.GetProperty("backup").GetString();
            opened = true;
            repair = false;
            static string Amount(JsonElement value) => (value.GetUInt64() / 100000000m).ToString("F8", CultureInfo.InvariantCulture) + " TAZ";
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
            Origin.Text = $"Wallet birthday   {birth:N0}";
            Last.Text = string.IsNullOrEmpty(last) ? "No blocks saved yet" : "Last scan   " + last;
            if (scanned is uint h && tip is uint t && t >= h && h >= birth)
                HeightText($"{h:N0} / {t:N0}", (double)(h + 1 - birth) / (t + 1 - birth));
            else HeightText("Ready to scan", 0);
            Status.Text = !network ? "OFFLINE" : scanned == tip ? "AT TIP" : "INCOMPLETE";
            Notice.Text = op switch
            {
                "restore" => "Address restored offline. Sync from the wallet birthday to rebuild balances.",
                "create" => "Testnet profile created. Save a backup and verify recovery before using this address.",
                "status" => "Saved view only. Choose a source to refresh.",
                _ => $"{reply.GetProperty("blocks").GetUInt32()} blocks scanned via {reply.GetProperty("source").GetString()}. " +
                    (scanned == tip ? "Session closed." : "Sync again to continue.")
            };
        }
        catch (OperationCanceledException) { Status.Text = "OFFLINE"; Notice.Text = "Stopped. Open the profile again to check the last saved block."; }
        catch (Exception) { Status.Text = "OFFLINE"; Notice.Text = "Testnet worker stopped. Reopen the profile to check saved state."; }
        finally
        {
            running = null;
            Buttons();
        }
        return null;
    }
}
