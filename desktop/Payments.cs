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
    InvoiceTerms? invoice;
    DateTimeOffset? pendingDeadline;

    internal bool CanTakeInvoice => main && invoice == null && running == null && pendingId == null && !InReview;

    internal void PrepareCheckout(InvoiceTerms terms)
    {
        if (!CanTakeInvoice || !terms.Fresh(DateTimeOffset.UtcNow)) throw new InvalidDataException();
        intent = "";
        invoice = terms;
        if (opened) { FillOrder(); Buttons(); }
        else Navigate("Open");
        CancelInvoice.Visibility = Visibility.Visible;
        Notice.Text = $"zkSNARK #{terms.Item}   /   {terms.Coins} ZEC. Check the order in Checkout before paying.";
    }

    internal void WithdrawInvoice(CheckoutPane origin)
    {
        if (invoice == null || !origin.Matches(invoice) || pendingId != null ||
            consent?.Task.IsCompletedSuccessfully == true) return;
        consent?.TrySetCanceled();
        ForgetOrder();
        Notice.Text = "Invoice cleared. Check your Zilk Road account before starting another payment.";
    }

    void ForgetOrder()
    {
        if (invoice == null) return;
        invoice = null;
        CancelInvoice.Visibility = Visibility.Collapsed;
        Destination.IsReadOnly = ValueInput.IsReadOnly = false;
        DestinationLabel.Text = "ORCHARD-ONLY ADDRESS   /   " + Network.ToUpperInvariant();
        Destination.Clear();
        ValueInput.Clear();
    }

    void FillOrder()
    {
        if (invoice == null) return;
        page = ShowSend;
        Destination.IsReadOnly = ValueInput.IsReadOnly = true;
        DestinationLabel.Text = $"zkSNARK #{invoice.Item}   /   ORCHARD   /   PAY BY {invoice.Expires.UtcDateTime:HH:mm:ss} UTC";
        Destination.Text = invoice.Address;
        ValueInput.Text = invoice.Coins;
    }

    bool MatchesInvoice(JsonElement review)
    {
        bool bound = review.TryGetProperty("purchase", out var order);
        if (invoice == null) return !bound;
        return bound && main && invoice.Fresh(DateTimeOffset.UtcNow) &&
            review.GetProperty("amount").GetInt64() == invoice.Amount &&
            review.GetProperty("recipient").GetString() == invoice.Address &&
            order.GetProperty("item").GetInt32() == invoice.Item &&
            order.GetProperty("listing").GetInt64() == invoice.Listing &&
            order.GetProperty("expires").GetInt64() == invoice.Expires.ToUnixTimeSeconds();
    }

    bool TooLate()
    {
        if (pendingDeadline is not DateTimeOffset deadline || deadline > DateTimeOffset.UtcNow.AddSeconds(90)) return false;
        Notice.Text = "Order deadline too close or past. Do not send. Sync to check for confirmation or block expiry.";
        return true;
    }
    bool retry, refresh;
    Button? page;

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
        ClearReceipts();
        History.Clear();
        Unlock.Clear();
        Details.Clear();
        PaymentStatus.Text = BroadcastHint.Text = "";
        pendingId = null;
        pendingDeadline = null;
        refresh = retry = false;
        page = ShowReceive;
    }

    void ShowPage(object sender, RoutedEventArgs args)
    {
        ConcealMemo();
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
        MemoPanel.IsEnabled = running == null && !repair;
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
        if (invoice != null && (!invoice.Fresh(DateTimeOffset.UtcNow) || Destination.Text != invoice.Address ||
            zats != (ulong)invoice.Amount))
        {
            Notice.Text = "Order changed or expired. Return to checkout and check its status.";
            return;
        }
        await Send("review", amount: zats);
    }

    void CancelReview(object sender, RoutedEventArgs args)
    {
        if (consent?.TrySetCanceled() != true) return;
        Sign.IsEnabled = DiscardReview.IsEnabled = false;
        Unlock.Clear();
    }

    void SignPayment(object sender, RoutedEventArgs args)
    {
        if (consent == null || consent.Task.IsCompleted) return;
        if (Unlock.SecurePassword.Length == 0)
        {
            Notice.Text = "Enter your backup passphrase to sign this payment.";
            Unlock.Focus();
            return;
        }
        Sign.IsEnabled = DiscardReview.IsEnabled = false;
        consent.TrySetResult(true);
    }

    async Task<byte[]> Approve(JsonElement review, CancellationToken token)
    {
        var fee = review.GetProperty("fee").GetUInt64();
        var amount = review.GetProperty("amount").GetUInt64();
        if (!MatchesInvoice(review) || review.GetProperty("network").GetString() != Chain || fee is 0 or > 2000 ||
            review.GetProperty("recipient").GetString() != Destination.Text ||
            !ParseAmount(ValueInput.Text, out var zats) || amount != zats)
            throw new InvalidDataException();
        ReviewTitle.Text = "Review   /   " + Network.ToUpperInvariant();
        if (invoice != null) ReviewTitle.Text = $"zkSNARK #{invoice.Item}";
        PayTo.Text = Destination.Text;
        PaymentId.Text = review.GetProperty("txid").GetString();
        Validity.Text = $"Target block {review.GetProperty("target")}    /    Expiry {review.GetProperty("expiry")}";
        if (invoice != null) Validity.Text += $"\nPay by {invoice.Expires.UtcDateTime:HH:mm:ss} UTC on mainnet";
        ReviewAmount.Text = Coins(amount);
        ReviewFee.Text = Coins(fee);
        ReviewTotal.Text = Coins(amount + fee);
        ReviewChange.Text = Amount(review.GetProperty("change"));
        Notice.Text = "Check the recipient and total. This offline review expires in five minutes.";
        consent = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Account.Visibility = Sources.Visibility = Stop.Visibility = Visibility.Collapsed;
        WalletCard.Visibility = Checkpoint.Visibility = Visibility.Collapsed;
        Approval.Visibility = Visibility.Visible;
        WalletScroll.ScrollToTop();
        Sign.IsEnabled = DiscardReview.IsEnabled = true;
        Unlock.Focus();
        await consent.Task.WaitAsync(TimeSpan.FromMinutes(5), token);
        token.ThrowIfCancellationRequested();
        if (!MatchesInvoice(review)) throw new InvalidDataException();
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
        ReviewTitle.Text = ReviewAmount.Text = ReviewFee.Text = ReviewTotal.Text = ReviewChange.Text = "";
        Approval.Visibility = Visibility.Collapsed;
        WalletCard.Visibility = Checkpoint.Visibility = opened ? Visibility.Visible : Visibility.Collapsed;
        Account.Visibility = Sources.Visibility = Visibility.Visible;
    }

    void LoadPayment(JsonElement reply)
    {
        var lines = new StringBuilder();
        string? prior = pendingId;
        pendingId = null;
        pendingDeadline = null;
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
                if (review.TryGetProperty("purchase", out var purchase))
                {
                    pendingDeadline = DateTimeOffset.FromUnixTimeSeconds(purchase.GetProperty("expires").GetInt64());
                    Details.Text += $"\nzkSNARK #{purchase.GetProperty("item").GetInt32()}   /   Pay by {pendingDeadline.Value.UtcDateTime:HH:mm:ss} UTC";
                    BroadcastHint.Text = "Verify the order is still unpaid in checkout. " + BroadcastHint.Text;
                }
                Destination.Clear();
                ValueInput.Clear();
                if (prior == null) page = ShowSend;
            }
            else if (state == "expired") lines.AppendLine("Last signed payment expired without confirmation.\n");
            else if (state != "mined") throw new InvalidDataException();
        }
        if (prior != null && pendingId == null) page = ShowHistory;
        ClearReceipts();
        foreach (var item in reply.GetProperty("history").EnumerateArray())
        {
            var delta = item.GetProperty("delta").GetInt64();
            if (delta > 0) Receipts.Items.Add(new Receipt(item.GetProperty("txid").GetString()!,
                item.GetProperty("height").GetUInt32(), Coins(delta)));
            lines.AppendLine($"{(delta > 0 ? "+" : "")}{Coins(delta)}   /   Block {item.GetProperty("height")}");
            lines.AppendLine($"{item.GetProperty("confirmations")} confirmations");
            lines.AppendLine(item.GetProperty("txid").GetString()).AppendLine();
        }
        if (Receipts.Items.Count > 0)
        {
            Receipts.SelectedIndex = 0;
            MemoPanel.Visibility = Visibility.Visible;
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
        if (TooLate()) return;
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
        if (TooLate()) return;
        await Send(pending.Retry ? "retry" : "broadcast", pending.Public);
    }
}
