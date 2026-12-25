using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading.Tasks;

namespace ZecClient;

public partial class Testnet
{
    internal static async Task Test()
    {
        var view = new Testnet();
        void Check(bool yes, string step)
        {
            if (!yes) throw new InvalidDataException(step + " / " + view.Notice.Text);
        }
        try
        {
            Wallet.Capture(view, "testnet-new");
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
            Check(address.StartsWith("utest1", StringComparison.Ordinal), "network");
            Wallet.Capture(view, "testnet-ready");
            string? file = await view.Send("export");
            Check(!string.IsNullOrEmpty(file), "export");
            view.Profile.Text = "restored";
            Check(!view.opened && view.Address.Text.Length == 0, "clear previous profile");
            view.Pass.Password = pass;
            await view.Send("restore", false, file);
            Check(view.opened && view.Address.Text == address && view.Progress.Value == 0, "restore");
            await view.Send("sync");
            Check(view.Status.Text == "AT TIP" && view.Progress.Value == 1, "sync");
            view.Profile.Text = "first";
            await view.Send("status");
            Check(view.opened && view.Status.Text == "OFFLINE" && view.Address.Text == address, "reopen");
            File.WriteAllText("desktop-pass.txt", "verified");
        }
        finally { view.Close(); }
    }
}
