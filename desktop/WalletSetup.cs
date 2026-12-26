using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ZecClient;

public partial class ChainWallet
{
    string mode = "Open", intent = "";
    bool useNode;

    void SwitchConnection(object sender, RoutedEventArgs args)
    {
        if (running != null) return;
        useNode = !useNode;
        Buttons();
    }
    internal bool InReview => consent != null || submission != null || (running != null && !syncing);
    internal bool Unlocked => opened;
    internal string ActiveName => opened ? Profile.Text : "";
    internal string BalanceText => opened ? Total.Text : "";
    internal string AvailableText => opened ? Confirmed.Text.Replace(" available","") : "";
    internal double Fraction => opened ? Progress.Value : 0;
    internal string HeightLabel => opened ? Scanned.Text : "Wallet locked";
    internal string CheckpointStatus => opened ? Status.Text : "LOCKED";
    void HideSaved()
    {
        SavedNames.Visibility = Visibility.Collapsed;
        SavedNames.ItemsSource = null;
        SavedButton.Content = "Show saved wallets";
    }

    void ToggleSaved(object sender, RoutedEventArgs e)
    {
        if (SavedNames.IsVisible) { HideSaved(); return; }
        var names = Wallets(main);
        if (names.Length == 0)
        {
            Notice.Text = "No saved wallets found on this network. Select Create or Restore above.";
            return;
        }
        SavedNames.ItemsSource = names;
        SavedNames.Visibility = Visibility.Visible;
        SavedButton.Content = "Hide names";
    }

    void PickSaved(object sender, SelectionChangedEventArgs e)
    {
        if (SavedNames.SelectedItem is not string name || mode != "Open" || running != null) return;
        HideSaved();
        Profile.Text = name;
        Pass.Focus();
    }

    internal static string[] Wallets(bool mainnet)
    {
        string? root = Environment.GetEnvironmentVariable(mainnet ? "ZEC_MAINNET_HOME" : "ZEC_TESTNET_HOME") ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ZecClient", mainnet ? "Mainnet" : "Testnet");
        try
        {
            if (!Path.IsPathFullyQualified(root) || !Directory.Exists(root)) return [];
            return new DirectoryInfo(root).EnumerateDirectories("profile-*")
                .Where(d => !d.Attributes.HasFlag(FileAttributes.ReparsePoint) &&
                    Regex.IsMatch(d.Name, @"^profile-[A-Za-z0-9_-]{1,32}$") &&
                    File.Exists(Path.Combine(d.FullName,"recovery.age")))
                .Select(d => d.Name[8..]).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { return []; }
    }

    internal void Navigate(string action, string? name = null)
    {
        if (running != null || InReview)
        {
            Notice.Text = "Finish or cancel the current wallet action before switching.";
            return;
        }
        if (opened && (action is "Create" or "Restore" || name != null && !name.Equals(Profile.Text, StringComparison.OrdinalIgnoreCase)))
            LockView();
        if (opened)
        {
            if (action is "Send" or "Receive" or "Activity")
                ShowPage(action == "Send" ? ShowSend : action == "Activity" ? ShowHistory : ShowReceive, new RoutedEventArgs());
            return;
        }
        if (action is "Create" or "Restore") name = null;
        intent = action is "Send" or "Receive" or "Activity" ? action : "";
        var names = Wallets(main);
        var next = action is "Create" or "Restore" ? action : action == "Open" || names.Length > 0 || invoice != null ? "Open" : "Create";
        ChooseMode(next);
        Profile.Text = name ?? (next == "Open" && names.Length == 1 ? names[0] : "");
        Prompt();
        if (Profile.Text.Length == 0) Profile.Focus(); else Pass.Focus();
    }

    void Prompt()
    {
        Notice.Text = invoice != null ? $"zkSNARK #{invoice.Item}   /   {invoice.Coins} ZEC. Unlock the wallet you want to pay from." :
            mode switch
            {
                "Create" => "Your wallet keys stay on this device. Save a backup after setup.",
                "Restore" => "You’ll need your encrypted backup file and its passphrase.",
                _ => intent.Length > 0 ? $"Unlock a saved wallet to continue to {intent}." : "Choose a wallet and enter its passphrase."
            };
    }

    void ChooseMode(string next)
    {
        if (opened || running != null) return;
        HideSaved();
        FieldError.Visibility = SecretError.Visibility = Visibility.Collapsed;
        WalletScroll.ScrollToTop();
        SavedButton.Visibility = next == "Open" ? Visibility.Visible : Visibility.Collapsed;
        if (mode != next)
        {
            Profile.Clear();
            Pass.Clear();
            Repeat.Clear();
        }
        mode = next;
        FormTitle.Text = mode switch { "Create" => "Create a wallet", "Restore" => "Restore a backup", _ => "Open a saved wallet" };
        FormHelp.Text = mode switch {
            "Create" => "Give it a name you’ll recognize.",
            "Restore" => "Choose a new name. Your other wallets stay unchanged.",
            _ => "Unlock with your backup passphrase."
        };
        NameHint.Text = mode == "Open" ? "Select a saved wallet or type its name." : "1–32 letters, numbers, hyphens or underscores.";
        GuideArt.Model = mode == "Restore" ? "Restore" : "Shield";
        GuideArt.InvalidateVisual();
        GuideTitle.Text = mode == "Restore" ? "Your backup stays intact" : "Your keys stay on this device";
        NextAfterSetup.Text = mode == "Restore" ? "Sync after restoring to rebuild the balance." : "Sync to check for new payments.";
        GuideText.Text = mode == "Restore" ? "Enter the original passphrase, then choose the .age file you saved in ZEC Client." :
            "Lock hides balances and clears the passphrase. Viewing data is still readable on disk.";
        RepeatBox.Visibility = mode == "Create" ? Visibility.Visible : Visibility.Collapsed;
        OpenWallet.Visibility = mode == "Open" ? Visibility.Visible : Visibility.Collapsed;
        RestoreBackup.Visibility = mode == "Restore" ? Visibility.Visible : Visibility.Collapsed;
        foreach (var button in new[] { OpenMode, NewButton, RestoreMode })
        {
            bool on = (string)button.Tag == mode;
            button.Background = (Brush)FindResource(on ? "Sun" : "Rule");
            button.Foreground = (Brush)FindResource(on ? "Ink" : "Text");
        }
        Prompt();
        Buttons();
    }

    void ModeClick(object sender, RoutedEventArgs e)
    {
        intent = "";
        ChooseMode((string)((Button)sender).Tag);
        Profile.Focus();
    }

    void DiscardInvoice(object sender, RoutedEventArgs e)
    {
        if (running != null || InReview) return;
        ForgetOrder();
        Notice.Text = "Invoice cleared. Check the order in Checkout before making another payment.";
    }

    bool ValidForm()
    {
        if (opened) return true;
        if (!Regex.IsMatch(Profile.Text, @"^[A-Za-z0-9_-]{1,32}$"))
        {
            FieldError.Text = "Use a name with letters, numbers, hyphens or underscores.";
            FieldError.Visibility = Visibility.Visible;
            Profile.Focus();
            return false;
        }
        if (Pass.Password.Trim().EnumerateRunes().Count() < 12)
        {
            SecretError.Text = "Enter at least 12 characters.";
            SecretError.Visibility = Visibility.Visible;
            Pass.Focus();
            return false;
        }
        if (mode == "Create" && Repeat.Password != Pass.Password)
        {
            SecretError.Text = "Passphrases don’t match. Please retype the second one.";
            SecretError.Visibility = Visibility.Visible;
            Repeat.Focus();
            return false;
        }
        return true;
    }

    internal void LeaveWallet()
    {
        HideSaved();
        ConcealMemo();
        Receipts.SelectedIndex = -1;
        Pass.Clear();
        Repeat.Clear();
        Unlock.Clear();
    }
}
