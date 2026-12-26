using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ZecClient;

public partial class ChainWallet
{
    string mode = "Open", intent = "";
    internal bool InReview => consent != null || submission != null || (running != null && !syncing);
    internal bool Unlocked => opened;
    internal string ActiveName => opened ? Profile.Text : "";
    internal string BalanceText => opened ? Total.Text : "";
    internal string AvailableText => opened ? Confirmed.Text.Replace(" available","") : "";
    internal double Fraction => opened ? Progress.Value : 0;
    internal string HeightLabel => opened ? Scanned.Text : "Wallet locked";
    internal string LatestReceipt => opened ? Latest.Text : "";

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
        if (running != null || InReview) return;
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
                "Create" => "Choose a name and passphrase, then select one server to get the starting block.",
                "Restore" => "Choose a new name, enter your backup passphrase, then select the .age file.",
                _ => intent.Length > 0 ? $"Unlock a saved wallet to continue to {intent}." : "Enter your saved wallet name and passphrase. Unlocking works offline."
            };
    }

    void ChooseMode(string next)
    {
        if (opened || running != null) return;
        if (mode != next)
        {
            Profile.Clear();
            Pass.Clear();
            Repeat.Clear();
        }
        mode = next;
        FormTitle.Text = mode switch { "Create" => "1   Create a wallet", "Restore" => "Restore a backup", _ => "Open a saved wallet" };
        FormHelp.Text = mode switch {
            "Create" => "The wallet and keys are created on this computer. Pick a name you will recognize.",
            "Restore" => "Restore your encrypted ZEC Client backup under a new name. Existing wallets stay untouched.",
            _ => "Use the local name you chose when you created this wallet. Your receiving address is different."
        };
        NameHint.Text = mode == "Open" ? "Find your saved wallets on Home." : "1–32 letters, numbers, hyphens or underscores. Stored locally.";
        GuideText.Text = mode == "Restore" ? "You need both the encrypted .age file and its original passphrase. Sync after restoring to rebuild your balance." :
            "Your passphrase unlocks the encrypted backup on this computer. Use Lock on a shared screen. Local viewing data remains readable on disk.";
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
            Notice.Text = "Enter a wallet name using letters, numbers, hyphens or underscores.";
            Profile.Focus();
            return false;
        }
        int count = Pass.SecurePassword.Length;
        if (count < 12)
        {
            Notice.Text = "Enter your backup passphrase. It must contain at least 12 characters.";
            Pass.Focus();
            return false;
        }
        if (mode == "Create" && Repeat.Password != Pass.Password)
        {
            Notice.Text = "The passphrases do not match. Repeat the same passphrase before choosing a server.";
            Repeat.Focus();
            return false;
        }
        return true;
    }

    internal void LeaveWallet()
    {
        ConcealMemo();
        Pass.Clear();
        Repeat.Clear();
        Unlock.Clear();
    }
}
