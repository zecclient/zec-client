using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace ZecClient;

public partial class ChainWallet
{
    sealed record Receipt(string Id, uint Height, string Value)
    {
        public override string ToString() => $"{Height}   {Id[..12]}…   {Value}";
    }

    void ClearReceipts()
    {
        ConcealMemo();
        Receipts.Items.Clear();
        MemoPanel.Visibility = Visibility.Collapsed;
    }

    void ConcealMemo()
    {
        MemoText.Clear();
        MemoText.Visibility = Visibility.Collapsed;
    }

    void HideMemo(object sender, RoutedEventArgs e) => ConcealMemo();
    void ReceiptChanged(object sender, SelectionChangedEventArgs e) => ConcealMemo();
    async void ReadLocal(object sender, RoutedEventArgs e) => await ReadReceipt(false);
    async void ReadPublic(object sender, RoutedEventArgs e) => await ReadReceipt(true);

    async Task ReadReceipt(bool allow)
    {
        if (running != null || !opened || repair || page != ShowHistory || Receipts.SelectedItem is not Receipt row) return;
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
        if (!opened || page != ShowHistory || Receipts.SelectedItem is not Receipt row || row.Id != receipt) return;
        var lines = reply.GetProperty("memos").EnumerateArray()
            .Select(v => v.GetString()).Where(v => !string.IsNullOrWhiteSpace(v));
        MemoText.Text = string.Join("\n\n", lines);
        MemoText.Visibility = MemoText.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        Status.Text = "OFFLINE";
        Notice.Text = MemoText.Text.Length == 0 ? "No incoming text memo found."
            : "Unverified message. Enter a code only in the sign-in page that requested it. Never share keys.";
    }
}
