using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ZecClient;

public partial class ChainWallet
{
    internal static async Task Test(bool mainnet, bool probe)
    {
        var view = new ChainWallet(mainnet);
        void Check(bool yes, string step)
        {
            if (!yes) throw new InvalidDataException(step + " / " + view.Notice.Text);
        }
        void CheckBounds(System.Windows.FrameworkElement action)
        {
            var edge = action.TranslatePoint(new System.Windows.Point(action.ActualWidth, 0), view).X;
            Check(view.ActualWidth <= 1096 && action.ActualWidth > 0 &&
                edge <= view.WalletScroll.ViewportWidth + 1 && edge >= action.ActualWidth, "clipped " + action.Name);
        }
        try
        {
            Check(view.Network == (mainnet ? "mainnet" : "testnet"), "network badge");
            view.Profile.Text = "first";
            if (probe)
            {
                view.Measure(new System.Windows.Size(1096,752));
                view.UpdateLayout();
                await view.Send("open");
                Check(!view.opened && view.Notice.Text.Contains("No wallet found"), "empty startup");
                File.WriteAllText("desktop-pass.txt", "verified");
                return;
            }
            Wallet.Capture(view, view.Network + "-new");
            view.Port.Text = Environment.GetEnvironmentVariable("ZEC_REPLAY_PORT") ?? throw new IOException();
            string pass = Convert.ToHexString(RandomNumberGenerator.GetBytes(18));
            view.Pass.Password = pass;
            await view.Send("create");
            Check(!view.opened, "repeat required");
            view.Repeat.Password = pass;
            await view.Send("create");
            Check(view.opened && view.Status.Text == "AT TIP" && view.Progress.Value == 1, "create");
            Check(view.Pass.Password.Length == 0 && view.Repeat.Password.Length == 0, "clear passwords");
            string address = view.Address.Text;
            Check(address.StartsWith(mainnet ? "u1" : "utest1", StringComparison.Ordinal), "network");
            Wallet.Capture(view, view.Network + "-ready");
            if (mainnet) Suite.TestHomeAmounts(view);
            Wallet.Capture(view, view.Network + "-receive-compact", 765, 565);
            Check(view.Total.TranslatePoint(new System.Windows.Point(view.Total.ActualWidth, 0), view.WalletCoin).X <= 1,
                "coin overlaps balance");
            Check(view.WalletScroll.ScrollableHeight <= 1, "receive requires scrolling");
            CheckBounds(view.CopyButton);
            CheckBounds(view.MakeRequest);
            CheckBounds(view.BackupButton);
            foreach (var bad in new[] { "0", "-1", "1e-2", ".1", "1.", " 1", "1,2", "0.000000001", "21000001" })
                Check(!ParseAmount(bad, out _), "invalid decimal");
            Check(ParseAmount("0.00000001", out var one) && one == 1, "one zatoshi");
            view.page = view.ShowSend;
            view.Buttons();
            view.Destination.Text = address;
            view.ValueInput.Text = "0.02";
            await view.Send("review", amount: 2000000);
            Check(view.Notice.Text.Contains("different account") && view.consent == null, "self-send");
            Wallet.Capture(view, view.Network + "-compose");
            var savedBalance = view.Confirmed.Text;
            view.Confirmed.Text = view.Coins(3000000) + " available";
            var sample = JsonSerializer.SerializeToElement(new {
                network = view.Chain, amount = 2000000, fee = 2000, change = 998000, txid = new string('a',64),
                recipient = address, target = 4100000, expiry = 4100120
            });
            var approval = view.Approve(sample, CancellationToken.None);
            Check(view.PayTo.Text == address && view.ReviewTotal.Text == "0.02002000 " + view.Unit &&
                view.ReviewAmount.Text == "0.02000000 " + view.Unit && view.ReviewFee.Text == "0.00002000 " + view.Unit &&
                view.ReviewChange.Text == "0.00998000 " + view.Unit, "review totals");
            Wallet.Capture(view, view.Network + "-review");
            CheckBounds(view.Sign);
            Wallet.Capture(view, view.Network + "-review-compact", 765, 565);
            CheckBounds(view.Sign);
            CheckBounds(view.DiscardReview);
            Check(view.WalletScroll.ScrollableHeight <= 1, "review requires scrolling");
            view.SignPayment(view.Sign, new System.Windows.RoutedEventArgs());
            Check(!approval.IsCompleted && view.Notice.Text.Contains("passphrase"), "empty signing passphrase");
            view.Unlock.Password = pass;
            view.DiscardReview.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            view.SignPayment(view.Sign, new System.Windows.RoutedEventArgs());
            Check(view.Unlock.Password.Length == 0 && !view.Sign.IsEnabled, "cancel clears review input");
            try { await approval; throw new InvalidDataException("approved after cancel"); }
            catch (OperationCanceledException) { }
            view.HideReview();
            Check(view.Unlock.Password.Length == 0 && view.consent == null, "cancelled");
            using var stop = new CancellationTokenSource();
            var timed = view.Approve(sample, stop.Token);
            stop.Cancel();
            try { await timed; throw new InvalidDataException("approved after timeout"); }
            catch (OperationCanceledException) { }
            view.HideReview();
            var approve = view.Approve(sample, CancellationToken.None);
            view.Unlock.Password = pass;
            view.SignPayment(view.Sign, new System.Windows.RoutedEventArgs());
            var data = await approve;
            try
            {
                var response = JsonSerializer.Deserialize<JsonElement>(data);
                Check(response.GetProperty("review").GetRawText() == sample.GetRawText() &&
                    response.GetProperty("op").GetString() == "approve", "approval changed");
            }
            finally { CryptographicOperations.ZeroMemory(data); view.HideReview(); }
            view.Confirmed.Text = savedBalance;
            view.LoadPayment(JsonSerializer.SerializeToElement(new {
                payment = new { state = "uncertain", review = sample }, history = Array.Empty<int>()
            }));
            view.Buttons();
            Check(view.retry && view.pendingId != null && view.BroadcastButtons.Visibility == System.Windows.Visibility.Visible, "explicit retry");
            Wallet.Capture(view, view.Network + "-pending");
            view.ShowSubmission(true);
            Check(view.SubmitPrompt.Text.Contains(view.PublicHost) && !view.Picker.IsEnabled, "submission review");
            Wallet.Capture(view, view.Network + "-submit");
            CheckBounds(view.ConfirmSubmit);
            view.HideSubmission();
            Check(view.Picker.IsEnabled && view.submission == null && view.pendingId != null, "cancel submission");
            string? file = await view.Send("export");
            Check(!string.IsNullOrEmpty(file), "export");
            view.ShowSubmission(false);
            view.CheckInactivity(view.lastInput + 299999);
            Check(view.opened, "early lock");
            view.CheckInactivity(view.lastInput + 300000);
            Check(!view.opened && view.submission == null && !view.idle.IsEnabled &&
                view.Profile.Text == "" && view.Address.Text == "" && view.History.Text == "" &&
                view.Details.Text == "" && view.Status.Text == "LOCKED" && view.pendingId == null, "idle lock");
            view.ConfirmSubmission(view.ConfirmSubmit, new System.Windows.RoutedEventArgs());
            Check(view.running == null && !view.opened, "stale confirmation");
            Wallet.Capture(view, view.Network + "-locked");
            view.Navigate("Restore");
            view.Profile.Text = "FIRST";
            view.Pass.Password = pass;
            await view.Send("restore", false, file);
            Check(!view.opened && view.Notice.Text.Contains("name is taken") && view.Pass.Password.Length == 0 &&
                Wallets(mainnet).Length == 1, "restore cannot overwrite saved wallet");
            view.Profile.Text = "restored";
            Check(!view.opened && view.Address.Text.Length == 0 && view.pendingId == null, "clear previous profile");
            view.Pass.Password = pass;
            await view.Send("restore", false, file);
            Check(view.opened && view.Address.Text == address && view.Progress.Value == 0, "restore");
            // The loopback server holds the request while the dispatcher handles input.
            var clock = Stopwatch.StartNew();
            var scan = view.Send("sync");
            Check(!scan.IsCompleted && view.Status.Text == "SYNCING", "scan started");
            var click = new System.Windows.RoutedEventArgs();
            view.ShowPage(view.ShowHistory, click);
            Check(view.ShowHistory.IsEnabled && view.Activity.Visibility == System.Windows.Visibility.Visible &&
                view.Receipts.Items.Count == 0 && view.EmptyActivity.Visibility == System.Windows.Visibility.Visible, "empty activity");
            Check(!view.MemoPanel.IsEnabled, "no memo during sync");
            view.ShowPage(view.ShowReceive, click);
            Check(view.Address.Text == address && view.Address.IsReadOnly && view.CopyButton.IsEnabled, "saved address");
            Check(!view.Picker.IsEnabled && !view.ShowSend.IsEnabled && !view.BackupButton.IsEnabled &&
                !view.ReviewButton.IsEnabled && !view.BroadcastLocal.IsEnabled && !view.Remote.IsEnabled, "busy controls");
            long stall = 0, last = 0;
            while (!scan.IsCompleted)
            {
                await Task.Delay(20);
                long now = clock.ElapsedMilliseconds;
                stall = Math.Max(stall, now - last);
                last = now;
            }
            await scan;
            Check(last >= 300 && stall <= 250 && view.ShowSend.IsEnabled && view.BackupButton.IsEnabled, "responsive scan");
            Check(view.Status.Text == "AT TIP" && view.Progress.Value == 1, "sync");
            Check(Wallets(mainnet).Length == 2, "original and restored profiles");
            if (mainnet) Suite.TestHomeAmounts(view);
            view.ShowPage(view.ShowHistory, click);
            object Row(char key, int height, long delta) => new {
                txid = new string(key,64), height, delta, confirmations = 4100011 - height
            };
            var receipt = Row('c',4100010,2000000);
            var spent = Row('d',4100004,-2002000);
            var history = JsonSerializer.SerializeToElement(new[] {
                receipt, spent, Row('a',4100003,7500000), Row('f',4099995,-500000), Row('b',4099980,1)
            });
            view.LoadReceipts(history);
            Check(view.Receipts.Items.Count == 5 && view.History.Text == "" && view.MemoText.Text == "", "private list");
            Wallet.Capture(view, view.Network + "-activity");
            Wallet.Capture(view, view.Network + "-activity-compact",765,565);
            Check(view.WalletScroll.ScrollableHeight <= 1, "activity list height");
            view.Receipts.SelectedIndex = 0;
            Check(view.PaymentDetail.Visibility == System.Windows.Visibility.Visible &&
                view.ReceiptAmount.Text == "+0.02 " + view.Unit && view.History.Text == new string('c',64) &&
                view.History.IsReadOnly && view.ReceiptBlock.Text.EndsWith("1 confirmation"), "receipt details");
            Wallet.Capture(view, view.Network + "-receipt-compact",765,565);
            CheckBounds(view.AllPayments);
            Check(view.WalletScroll.ScrollableHeight <= 1, "receipt detail height");
            var message = JsonSerializer.SerializeToElement(new { memos = new[] { "example text" } });
            view.DisplayMemo(message, new string('a',64));
            Check(view.MemoText.Text == "", "ignore stale memo");
            view.DisplayMemo(message, new string('c',64));
            Check(view.MemoText.Text == "example text" && view.Status.Text == "AT TIP" &&
                view.MemoDisplay.Visibility == System.Windows.Visibility.Visible,
                "memo display");
            Wallet.Capture(view, view.Network + "-memo-compact",765,565);
            Check(view.WalletScroll.ScrollableHeight <= 1, "memo detail height");
            view.LoadReceipts(JsonSerializer.SerializeToElement(new[] { spent, receipt }));
            Check(view.Receipts.SelectedIndex == 1 && view.MemoText.Text == "" && view.History.Text == new string('c',64),
                "keep selected transaction after sync and clear memo");
            view.CloseReceipt(view.AllPayments, click);
            Check(view.History.Text == "" && view.Receipts.SelectedIndex == -1, "return to payments");
            view.Receipts.SelectedIndex = 0;
            view.DisplayMemo(message, new string('d',64));
            Check(view.MemoPanel.Visibility == System.Windows.Visibility.Collapsed && view.MemoText.Text == "" &&
                view.ReceiptAmount.Text == "-0.02002 " + view.Unit && view.ReceiptDirection.Text == "Spent", "debit has no memo");
            view.LoadReceipts(JsonSerializer.SerializeToElement(new[] { receipt }));
            Check(view.Receipts.SelectedIndex == -1 && view.History.Text == "", "clear missing receipt");
            view.Receipts.SelectedIndex = 0;
            view.DisplayMemo(message, new string('c',64));
            view.ShowPage(view.ShowReceive, click);
            Check(view.MemoText.Text == "" && !view.MemoText.CanUndo && view.History.Text == "", "conceal memo");
            view.Navigate("Create");
            Check(!view.opened && view.Receipts.Items.Count == 0 && view.Address.Text == "" &&
                view.Profile.Text == "" && view.MemoText.Text == "", "clear prior wallet before create");
            view.Profile.Text = "other";
            string otherPass = Convert.ToHexString(RandomNumberGenerator.GetBytes(18));
            view.Pass.Password = view.Repeat.Password = otherPass;
            await view.Send("create");
            Check(view.opened && view.Address.Text != address && Wallets(mainnet).Length == 3, "independent local wallet");
            view.Navigate("Activity", "restored");
            Check(!view.opened && view.Profile.Text == "restored" && view.Address.Text == "" &&
                view.Pass.Password.Length == 0 && view.Receipts.Items.Count == 0, "switch to restored profile");
            view.Pass.Password = pass;
            await view.Send("open");
            Check(view.opened && view.Address.Text == address && view.page == view.ShowHistory &&
                view.Receipts.Items.Count == 0, "open activity on intended wallet");
            var interrupted = view.Send("sync");
            Check(view.running != null && view.LockButton.IsEnabled, "lock available while busy");
            view.LockView();
            await interrupted;
            Check(!view.opened && view.Address.Text == "" && view.Status.Text == "LOCKED" &&
                view.Receipts.Items.Count == 0 && view.ReceiptBlock.Text == "" && view.ReceiptAmount.Text == "" &&
                view.History.Text == "" && view.MemoText.Text == "", "late sync reply");
            if (mainnet)
            {
                var order = new InvoiceTerms(42, 91, 2000000, address, DateTimeOffset.UtcNow.AddMinutes(15));
                using var pipe = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(order));
                view.PrepareCheckout(await App.ReadInvoice(pipe));
                using var oversized = new MemoryStream(new byte[2049]);
                try { await App.ReadInvoice(oversized); throw new Exception("accepted oversized invoice"); }
                catch (InvalidDataException) { }
            }
            view.Profile.Text = "first";
            await view.Send("status");
            Check(!view.opened && view.Address.Text == "", "locked status");
            view.Pass.Password = otherPass;
            await view.Send("open");
            Check(!view.opened && view.Pass.Password.Length == 0 && view.Address.Text == "" &&
                view.Receipts.Items.Count == 0, "reject another wallet's password");
            view.Pass.Password = pass;
            await view.Send("open");
            Check(view.opened && view.Status.Text == "OFFLINE" && view.Address.Text == address, "reopen");
            if (mainnet)
            {
                Check(view.invoice != null && view.Destination.IsReadOnly && view.Destination.Text == address &&
                    view.ValueInput.IsReadOnly && view.ValueInput.Text == "0.02" && !view.MatchesInvoice(sample),
                    "checkout cannot become ordinary send");
                sample = JsonSerializer.SerializeToElement(new {
                    network = view.Chain, amount = 2000000, fee = 2000, change = 998000, txid = new string('b',64),
                    recipient = address, target = 4100000, expiry = 4100120,
                    purchase = new { item = 42, listing = 91, expires = view.invoice!.Expires.ToUnixTimeSeconds() }
                });
                Check(view.MatchesInvoice(sample), "checkout context");
                view.pendingDeadline = DateTimeOffset.UtcNow.AddSeconds(30);
                Check(view.TooLate(), "late order refused");
                view.pendingDeadline = null;
            }
            else
            {
                view.Destination.Text = address;
                view.ValueInput.Text = "0.02";
            }
            var interruptedApproval = view.Approve(sample, CancellationToken.None);
            if (mainnet)
            {
                Wallet.Capture(view, "mainnet-order-compact", 765, 565);
                CheckBounds(view.DiscardReview);
                CheckBounds(view.Sign);
                Check(view.ReviewTitle.Text.Contains("#42") && view.Validity.Text.Contains("Pay by") &&
                    view.WalletScroll.ScrollableHeight <= 1, "order review layout");
            }
            view.Unlock.Password = pass;
            view.LockView();
            try { await interruptedApproval; throw new InvalidDataException("approved after lock"); }
            catch (OperationCanceledException) { }
            Check(view.invoice == null && !view.Destination.IsReadOnly && !view.ValueInput.IsReadOnly, "clear checkout");
            Check(view.consent == null && view.Unlock.Password.Length == 0 && view.PayTo.Text == "" &&
                view.ReviewAmount.Text == "" && view.ReviewFee.Text == "" && view.ReviewTotal.Text == "" &&
                view.ReviewChange.Text == "" && view.ReviewTitle.Text == "" && view.PaymentId.Text == "" && view.Validity.Text == "" &&
                view.Destination.Text == "" && view.ValueInput.Text == "" && !view.Destination.CanUndo, "review lock");
            File.WriteAllText("desktop-pass.txt", $"verified {stall}");
        }
        finally { view.Close(); }
    }
}
