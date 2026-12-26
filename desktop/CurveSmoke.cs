using System;
using System.Buffers.Binary;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace ZecClient;

public partial class Terminal
{
    const string SampleMint = "4vJ9JU1bJJE96FWSJKvHsmmFADCg4gpZQff4P3bkLKi";
    const string SampleCurve = "3KbZjpZ3okKkZjb46JDyix1GH1rKFqxb459cS67dpDhk";
    enum CurveCase { Open, Stale, OtherMint, WrongOwner, WrongType, WrongDecimals, BadReserve, Complete }

    static object CurveFixture(JsonElement request, CurveCase scenario)
    {
        var args = request.GetProperty("params");
        var options = args[1];
        var slice = options.GetProperty("dataSlice");
        if (request.GetProperty("id").GetInt32() != 1 || request.GetProperty("jsonrpc").GetString() != "2.0" ||
            args.GetArrayLength() != 2 || args[0].GetArrayLength() != 2 ||
            args[0][0].GetString() != SampleMint || args[0][1].GetString() != SampleCurve ||
            options.GetProperty("commitment").GetString() != "finalized" ||
            options.GetProperty("encoding").GetString() != "base64" ||
            slice.GetProperty("offset").GetInt32() != 0 || slice.GetProperty("length").GetInt32() != 166)
            throw new InvalidDataException();

        const string token = "TokenzQdBNbLqP5VEhdkAS6EPFLC1PHnBqCXEpPxuEb";
        const string pump = "6EF8rrecthR5Dkzon8Nwu78hRvfCKubJ14M5uBEwF6P";
        byte[] mint = new byte[166], curve = new byte[166];
        BinaryPrimitives.WriteUInt64LittleEndian(mint.AsSpan(36), 1000000000000000);
        mint[44] = scenario == CurveCase.WrongDecimals ? (byte)8 : (byte)6;
        mint[45] = mint[165] = 1;
        new byte[] {23,183,248,55,96,216,172,96}.CopyTo(curve,0);
        void Put(int offset, ulong amount) => BinaryPrimitives.WriteUInt64LittleEndian(curve.AsSpan(offset), amount);
        Put(8, 900000000000000);
        Put(16, 900000000);
        Put(24, scenario == CurveCase.Complete ? 0UL : 600000000000000UL);
        Put(32, scenario == CurveCase.BadReserve ? 900000001UL : 500000000UL);
        Put(40, 1000000000000000);
        if (scenario == CurveCase.Complete) curve[48] = 1;
        if (scenario == CurveCase.WrongType) curve[0] = 0;
        if (scenario != CurveCase.OtherMint)
            Convert.FromHexString("8769d3af5983df446c4ebf258400afda125d71c13f12c6147cfbca313c9ef213").CopyTo(curve,83);
        object Account(string owner, byte[] bytes) =>
            new { owner, executable = false, space = 206, data = new[] { Convert.ToBase64String(bytes), "base64" } };
        int slot = scenario == CurveCase.Stale ? 99 : 100;
        var value = new[] { Account(token, mint), Account(scenario == CurveCase.WrongOwner ? token : pump, curve) };
        return new { jsonrpc = "2.0", id = 1, result = new { context = new { slot }, value } };
    }

    async Task TestCurves(Replay replay, Action<bool,string> check)
    {
        var pane = curves!;
        int before = replay.Seen.Count;
        pane.LookupMint.Text = "invalid";
        await RefreshCurves(0);
        check(replay.Seen.Count == before && pane.Book == null, "reject bad mint locally");
        pane.LookupMint.Text = SampleMint;
        await RefreshCurves(0);
        var snapshot = pane.Book;
        check(pane.Rows.Items.Count == 1 && pane.CurveAddress.Text == SampleCurve && pane.Supply.Text == "1,000,000,000" &&
            pane.Left.Text == "600,000,000" && pane.Watch.IsEnabled && pane.Mint.Text == SampleMint, "curve identity");
        pane.Amount.Text = "1";
        check(pane.Output.Text == "≈ 90000000 Token" && pane.Impact.Text == "10.00% price impact", "curve buy");
        pane.Amount.Text = "20";
        check(pane.Output.Text.StartsWith("Outside"), "curve range");
        pane.Direction.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        pane.Amount.Text = "100000000";
        check(pane.Output.Text == "≈ 0.9 ZEC" && replay.Seen.Count == before + 1, "local curve sell");
        replay.Curve = CurveCase.Stale;
        await RefreshCurves(0, true);
        check(ReferenceEquals(snapshot, pane.Book) && pane.Amount.Text == "100000000", "ignore older curve");
        replay.Curve = CurveCase.Open;
        await RefreshCurves(0, true);
        check(!ReferenceEquals(snapshot, pane.Book) && pane.Output.Text == "≈ 0.9 ZEC", "keep size and side on update");
        WatchCurves();
        check(watch.IsEnabled, "watch mint");
        pane.LookupMint.Clear();
        check(!watch.IsEnabled && pane.Book == null && pane.CurveAddress.Text == "" && pane.Mint.Text == "", "stop on edit");
        pane.LookupMint.Text = SampleMint;
        foreach (var fault in new[] { CurveCase.OtherMint, CurveCase.WrongOwner, CurveCase.WrongType,
            CurveCase.WrongDecimals, CurveCase.BadReserve })
        {
            replay.Curve = fault;
            snapshot = pane.Book;
            await RefreshCurves(0);
            check(pane.Book?.Items.Length == 0 && !ReferenceEquals(snapshot, pane.Book) && !pane.Watch.IsEnabled,
                "reject curve " + fault);
        }
        replay.Curve = CurveCase.Complete;
        await RefreshCurves(0);
        check(pane.Left.Text == "0" && pane.State.Text == "Complete" && pane.Calculator.Visibility == Visibility.Collapsed &&
            pane.Output.Text == "", "completed curve");
    }
}
