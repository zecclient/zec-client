using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace ZecClient;

public partial class ChainWallet
{
    sealed record Receipt(string Id, uint Height, long Delta, uint Confirmations, string Unit)
    {
        public bool Incoming => Delta > 0;
        public string Direction => Incoming ? "Received" : Delta < 0 ? "Spent" : "No change";
        public string Arrow => Incoming ? "↙" : Delta < 0 ? "↗" : "↔";
        public string Block => FormattableString.Invariant($"Block {Height:N0}");
        public string Count => Confirmations == 1 ? "1 confirmation" : FormattableString.Invariant($"{Confirmations:N0} confirmations");
        public string Amount => FormattableString.Invariant($"{Delta / 100000000m:+0.########;-0.########;0} {Unit}");
        public override string ToString() => $"{Direction} {Amount}, {Block}, {Count}";
    }

    void ClearReceipts()
    {
        Receipts.Items.Clear();
        ActivityCount.Text = "";
        ExpiredPayment.Visibility = Visibility.Collapsed;
        EmptyActivity.Visibility = Visibility.Visible;
        ShowReceipt(null);
    }

    void LoadReceipts(JsonElement history)
    {
        string? selected = (Receipts.SelectedItem as Receipt)?.Id;
        Receipts.Items.Clear();
        int restore = -1;
        foreach (var item in history.EnumerateArray())
        {
            string id = item.GetProperty("txid").GetString()!;
            if (id == selected) restore = Receipts.Items.Count;
            Receipts.Items.Add(new Receipt(id, item.GetProperty("height").GetUInt32(),
                item.GetProperty("delta").GetInt64(), item.GetProperty("confirmations").GetUInt32(), Unit));
        }
        int count = Receipts.Items.Count;
        ActivityCount.Text = count == 0 ? "" : count == 1 ? "1 payment" : $"{count} payments";
        EmptyActivity.Visibility = count > 0 ? Visibility.Collapsed : Visibility.Visible;
        if (restore >= 0) Receipts.SelectedIndex = restore;
        else ShowReceipt(null);
    }

    void ShowReceipt(Receipt? row)
    {
        ConcealMemo();
        ActivityList.Visibility = row == null ? Visibility.Visible : Visibility.Collapsed;
        PaymentDetail.Visibility = row == null ? Visibility.Collapsed : Visibility.Visible;
        ReceiptDirection.Text = row?.Direction ?? "";
        ReceiptAmount.Text = row?.Amount ?? "";
        ReceiptBlock.Text = row == null ? "" : row.Block + "   /   " + row.Count;
        History.Text = row?.Id ?? "";
        MemoPanel.Visibility = row?.Incoming == true ? Visibility.Visible : Visibility.Collapsed;
    }

    void CloseReceipt(object sender, RoutedEventArgs e)
    {
        int index = Receipts.SelectedIndex;
        Receipts.SelectedIndex = -1;
        if (index >= 0) Receipts.ScrollIntoView(Receipts.Items[index]);
        Receipts.Focus();
    }

    void ConcealMemo()
    {
        MemoText.Clear();
        MemoDisplay.Visibility = Visibility.Collapsed;
        PaymentIdentity.Visibility = MemoActions.Visibility = Visibility.Visible;
    }

    void HideMemo(object sender, RoutedEventArgs e) => ConcealMemo();
    void ReceiptChanged(object sender, SelectionChangedEventArgs e)
    {
        ShowReceipt(Receipts.SelectedItem as Receipt);
        if (Receipts.SelectedIndex >= 0 && Activity.IsVisible) AllPayments.Focus();
    }
    async void ReadLocal(object sender, RoutedEventArgs e) => await ReadReceipt(false);
    async void ReadPublic(object sender, RoutedEventArgs e) => await ReadReceipt(true);

    async Task ReadReceipt(bool allow)
    {
        if (running != null || !opened || repair || page != ShowHistory || Receipts.SelectedItem is not Receipt { Incoming: true } row) return;
        ConcealMemo();
        string host = Host(allow);
        if (allow && MessageBox.Show(Window.GetWindow(this),
            $"Request this transaction from {host} once?\n\n{row.Id}\n\nThe server sees your IP and transaction ID. The memo is decrypted locally.",
            "Read incoming memo", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        if (!ReferenceEquals(Receipts.SelectedItem, row) || !opened || page != ShowHistory || host != Host(allow)) return;
        await Send("memo", allow, receipt: row.Id);
    }

    void DisplayMemo(JsonElement reply, string? receipt)
    {
        if (!opened || page != ShowHistory || Receipts.SelectedItem is not Receipt { Incoming: true } row || row.Id != receipt) return;
        var lines = reply.GetProperty("memos").EnumerateArray()
            .Select(v => v.GetString()).Where(v => !string.IsNullOrWhiteSpace(v));
        MemoText.Text = string.Join("\n\n", lines);
        if (MemoText.Text.Length > 0)
        {
            PaymentIdentity.Visibility = MemoActions.Visibility = Visibility.Collapsed;
            MemoDisplay.Visibility = Visibility.Visible;
            MemoText.ScrollToHome();
        }
        Notice.Text = MemoText.Text.Length == 0 ? "No incoming text memo found."
            : "Unverified memo. Only enter a code on the page that requested it. Never share keys.";
    }
}
