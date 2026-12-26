using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace ZecClient;

public partial class ChainWallet
{
    TaskCompletionSource<bool>? consent;
    string? pendingId;
    bool retry, refresh;
    Button? page;

    void Lab(object sender, RoutedEventArgs args) => Launch("--lab");
    void Inspect(object sender, RoutedEventArgs args) => Launch("--terminal");
    void Launch(string mode)
    {
        try
        {
            Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "ZecClient.exe"), mode)
                { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory })?.Dispose();
        }
        catch (Exception) { Notice.Text = "Could not open the selected tool."; }
    }

    string Coins(decimal zats) => (zats / 100000000m).ToString("F8", CultureInfo.InvariantCulture) + " " + Unit;
    string Amount(JsonElement value) => Coins(value.GetUInt64());

    static bool ParseAmount(string value, out ulong zats)
    {
        zats = 0;
        if (value.Length is 0 or > 17 || value[0] == '.' || value[^1] == '.' ||
            (value.Contains('.') && value.Length - value.IndexOf('.') > 9) ||
            !decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var coins) ||
            coins <= 0 || coins > 21000000m) return false;
        zats = (ulong)(coins * 100000000m);
        return true;
    }

    void ClearPayment()
    {
        HideSubmission();
        Destination.Clear();
        ValueInput.Clear();
        History.Clear();
        Unlock.Clear();
        Details.Clear();
        PaymentStatus.Text = BroadcastHint.Text = "";
        pendingId = null;
        refresh = retry = false;
        page = ShowReceive;
    }

    void ShowPage(object sender, RoutedEventArgs args)
    {
        page = (Button)sender;
        Buttons();
    }

    void UpdatePayment()
    {
        page ??= ShowReceive;
        static Visibility If(bool yes) => yes ? Visibility.Visible : Visibility.Collapsed;
        bool outgoing = opened && pendingId != null && page == ShowSend;
        Nav.Visibility = If(opened);
        Receive.Visibility = If(opened && page == ShowReceive);
        Compose.Visibility = If(opened && page == ShowSend && !outgoing);
        Activity.Visibility = If(opened && page == ShowHistory);
        Outgoing.Visibility = If(outgoing);
        foreach (var tab in new[] { ShowReceive, ShowSend, ShowHistory })
        {
            tab.Background = (System.Windows.Media.Brush)FindResource(tab == page ? "Gold" : "Rule");
            tab.Foreground = (System.Windows.Media.Brush)FindResource(tab == page ? "Ink" : "Text");
        }
        ShowSend.Content = pendingId == null ? "Send" : "Pending";
        ReviewButton.IsEnabled = !refresh && !repair;
        BroadcastButtons.Visibility = If(outgoing && !refresh && !repair);
        string action = retry ? "Retry same payment" : "Broadcast";
        BroadcastLocal.Content = action + " locally";
        BroadcastPublic.Content = action + " via public server once";
    }

    async void StartReview(object sender, RoutedEventArgs args)
    {
        if (pendingId != null || refresh || repair) return;
        if (!ParseAmount(ValueInput.Text, out var zats))
        {
            Notice.Text = $"Enter a positive {Unit} amount with up to eight decimal places.";
            return;
        }
        await Send("review", amount: zats);
    }

    void SignPayment(object sender, RoutedEventArgs args)
    {
        if (Unlock.SecurePassword.Length == 0) { Unlock.Focus(); return; }
        Sign.IsEnabled = false;
        consent?.TrySetResult(true);
    }

    async Task<byte[]> Approve(JsonElement review, CancellationToken token)
    {
        var fee = review.GetProperty("fee").GetUInt64();
        var amount = review.GetProperty("amount").GetUInt64();
        if (review.GetProperty("network").GetString() != Chain || fee is 0 or > 2000 ||
            review.GetProperty("recipient").GetString() != Destination.Text ||
            !ParseAmount(ValueInput.Text, out var zats) || amount != zats)
            throw new InvalidDataException();
        ReviewTitle.Text = "Review   /   " + Network.ToUpperInvariant();
        PayTo.Text = Destination.Text;
        PaymentId.Text = review.GetProperty("txid").GetString();
        Validity.Text = $"Target block {review.GetProperty("target")}    /    Expiry {review.GetProperty("expiry")}";
        Breakdown.Text = $"Payment   {Coins(amount)}\nFee       {Coins(fee)}\nTotal     {Coins(amount + fee)}\nChange    {Amount(review.GetProperty("change"))}";
        Notice.Text = "Offline review. Cancel to discard. This approval expires in five minutes.";
        consent = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Account.Visibility = Sources.Visibility = Visibility.Collapsed;
        Approval.Visibility = Visibility.Visible;
        Sign.IsEnabled = true;
        Unlock.Focus();
        await consent.Task.WaitAsync(TimeSpan.FromMinutes(5), token);
        token.ThrowIfCancellationRequested();
        Notice.Text = "Signing and checking the proof locally…";
        var reply = JsonSerializer.SerializeToUtf8Bytes(new { op = "approve", review, password = Unlock.Password });
        Unlock.Clear();
        return reply;
    }

    void HideReview()
    {
        if (consent == null) return;
        consent = null;
        Unlock.Clear();
        PayTo.Clear();
        PaymentId.Clear();
        Validity.Text = "";
        Breakdown.Text = "";
        Approval.Visibility = Visibility.Collapsed;
        Account.Visibility = Sources.Visibility = Visibility.Visible;
    }

    void LoadPayment(JsonElement reply)
    {
        var lines = new StringBuilder();
        string? prior = pendingId;
        pendingId = null;
        var payment = reply.GetProperty("payment");
        if (payment.ValueKind == JsonValueKind.Object)
        {
            var review = payment.GetProperty("review");
            if (review.GetProperty("network").GetString() != Chain) throw new InvalidDataException();
            string state = payment.GetProperty("state").GetString()!;
            if (state is "signed" or "uncertain" or "submitted")
            {
                pendingId = review.GetProperty("txid").GetString() ?? throw new InvalidDataException();
                retry = state != "signed";
                PaymentStatus.Text = state switch
                {
                    "signed" => "Signed locally",
                    "submitted" => "Waiting for confirmation",
                    _ => "Submission uncertain"
                };
                Details.Text = $"{Amount(review.GetProperty("amount"))}   +   {Amount(review.GetProperty("fee"))} fee\n" +
                    $"To   {review.GetProperty("recipient")}\nID   {pendingId}\nExpires at block {review.GetProperty("expiry")}";
                BroadcastHint.Text = (retry ? "Sync first. Retry sends the same signed bytes. " : "") +
                    "The selected server sees the transaction, your IP and requested blocks.";
                Destination.Clear();
                ValueInput.Clear();
                if (prior == null) page = ShowSend;
            }
            else if (state == "expired") lines.AppendLine("Last signed payment expired without confirmation.\n");
            else if (state != "mined") throw new InvalidDataException();
        }
        if (prior != null && pendingId == null) page = ShowHistory;
        foreach (var item in reply.GetProperty("history").EnumerateArray())
        {
            var delta = item.GetProperty("delta").GetInt64();
            lines.AppendLine($"{(delta > 0 ? "+" : "")}{Coins(delta)}   /   Block {item.GetProperty("height")}");
            lines.AppendLine($"{item.GetProperty("confirmations")} confirmations");
            lines.AppendLine(item.GetProperty("txid").GetString()).AppendLine();
        }
        History.Text = lines.Length == 0 ? "No mined activity in this scan." : lines.ToString().TrimEnd();
    }

    void SubmitLocal(object sender, RoutedEventArgs args) => ShowSubmission(false);
    void SubmitPublic(object sender, RoutedEventArgs args) => ShowSubmission(true);

    record Submission(string Id, bool Retry, bool Public, string Host);
    Submission? submission;
    string Host(bool allow) => allow ? PublicHost : "127.0.0.1:" + Port.Text;

    void ShowSubmission(bool allow)
    {
        if (!opened || pendingId == null || refresh || repair || running != null || page != ShowSend) return;
        submission = new(pendingId, retry, allow, Host(allow));
        string action = retry ? "Resubmit this exact signed payment" : "Broadcast this signed payment";
        SubmitPrompt.Text = $"{action} on {Network} via {submission.Host}?";
        ConfirmSubmit.Content = retry ? "Retry same payment" : "Broadcast now";
        Picker.IsEnabled = Nav.IsEnabled = false;
        Sources.Visibility = Visibility.Collapsed;
        SubmitPanel.Visibility = Visibility.Visible;
        Notice.Text = "Check the selected server before submitting. Cancel keeps the payment on disk.";
        DismissSubmit.Focus();
    }

    void HideSubmission()
    {
        if (submission == null) return;
        submission = null;
        SubmitPrompt.Text = "";
        SubmitPanel.Visibility = Visibility.Collapsed;
        Sources.Visibility = Visibility.Visible;
        Picker.IsEnabled = Nav.IsEnabled = true;
    }

    void CancelSubmission(object sender, RoutedEventArgs args)
    {
        HideSubmission();
        Notice.Text = "Submission cancelled. The saved payment is unchanged.";
    }

    async void ConfirmSubmission(object sender, RoutedEventArgs args)
    {
        var pending = submission;
        HideSubmission();
        if (pending == null || !opened || refresh || repair || page != ShowSend ||
            pending.Id != pendingId || pending.Retry != retry || pending.Host != Host(pending.Public)) return;
        await Send(pending.Retry ? "retry" : "broadcast", pending.Public);
    }
}
