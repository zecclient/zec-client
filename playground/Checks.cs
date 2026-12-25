using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace ZecPlayground;

internal static class Checks
{
    internal static void Require(bool pass, string reason)
    {
        if (!pass) throw new InvalidOperationException(reason);
    }

    private static void Boundary(CompilerSet tools)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var outside = Path.GetTempFileName();
        try
        {
            File.WriteAllText(outside, "synthetic");
            Environment.SetEnvironmentVariable("ZEC_PLAYGROUND_CANARY", "synthetic");
            string code = Input.Resource("Boundary.lean")
                .Replace("CANARY_PATH", outside.Replace('\\', '/').Replace("\"", "\\\""))
                .Replace("CANARY_PORT", port.ToString());
            var result = Runner.Execute(tools, new(true, code, "", ""), Check.Test, default);
            Require(result.Code == 0 && result.Output.Trim() == "denials checked" && !listener.Pending(),
                "Sandbox boundary check failed. " + result.Output);
        }
        finally
        {
            Environment.SetEnvironmentVariable("ZEC_PLAYGROUND_CANARY", null);
            File.Delete(outside);
        }
    }

    private static void ChangeNotifications()
    {
        var folder = Directory.CreateTempSubdirectory("proof-test-");
        try
        {
            var sub = folder.CreateSubdirectory("lib");
            string file = Path.Combine(sub.FullName, "fixture");
            File.WriteAllText(file, "a");
            using var probe = new CompilerSet(folder.FullName);
            sub.LastWriteTimeUtc = DateTime.UtcNow.AddMinutes(-1);
            Require(!probe.Changed.WaitHandle.WaitOne(150), "Folder timestamp changed the session.");
            File.WriteAllText(file, "b");
            Require(probe.Changed.WaitHandle.WaitOne(2000), "Missed equal-length file change.");
            using var extra = new CompilerSet(folder.FullName);
            File.Move(file, file + ".moved");
            Require(extra.Changed.WaitHandle.WaitOne(2000), "Missed file rename.");
        }
        finally { folder.Delete(true); }
    }

    internal static Dictionary<string, long> Run(CompilerSet tools)
    {
        Dictionary<string, long> timings = new();
        var clock = Stopwatch.StartNew();
        tools.Verify(default);
        timings["verify_ms"] = clock.ElapsedMilliseconds;
        var lean = Input.Example(true);
        var rattle = Input.Example(false);
        void Run(Input sample, Check check, bool success, string contains, string metric = "")
        {
            clock.Restart();
            var result = Runner.Execute(tools, sample, check, default);
            Require((result.Code == 0) == success && result.Output.Contains(contains, StringComparison.OrdinalIgnoreCase),
                $"Check failed for {check}. {result.Code:x8} {result.Output}");
            if (metric.Length == 0) return;
            timings[metric + "_ms"] = clock.ElapsedMilliseconds;
            timings[metric + "_bytes"] = result.PeakBytes;
        }

        for (int i = 0; i < 3; i++)
        {
            Run(lean, Check.Test, true, "15 payment cases matched", "lean_" + i);
            Run(rattle, Check.Build, true, "13 source obligations checked", "rattle_" + i);
        }
        Boundary(tools);
        ChangeNotifications();
        Run(lean, Check.Build, true, "");
        Run(lean, Check.Proof, true, "'conserved' depends on axioms");
        Run(lean with { Source = "theorem invalid : 0 = 1 := by rfl" }, Check.Build, false, "error");
        Run(lean with { Source = "theorem admitted : False := by sorry", Symbol = "admitted" }, Check.Proof, false, "sorry");
        Run(lean with { Source = "def main : IO Unit := throw (IO.userError \"bad case\")" }, Check.Test, false, "bad case");
        Run(rattle, Check.Proof, true, "13 source obligations checked");
        Run(rattle, Check.Test, true, "playground_case_3");
        Run(rattle with { Cases = "20 10 1 1 = 8" }, Check.Test, false, "counterexample");
        Run(rattle with { Source = rattle.Source.Replace("funds - payment - fee", "funds - payment") },
            Check.Proof, false, "counterexample");
        Run(rattle with { Source = "invalid" }, Check.Build, false, "model.rt");
        foreach (var invalid in new[] { rattle with { Source = "" }, rattle with { Cases = "1 2 = -3" },
                rattle with { Symbol = "change\n}" }, rattle with { Source = new string('a', 65537) } })
        {
            try
            {
                invalid.Prepare(Check.Test, ".");
                throw new InvalidOperationException("Invalid model accepted.");
            }
            catch (InvalidDataException) { }
        }
        try
        {
            Runner.Execute(tools, lean with { Source = "def main : IO Unit := IO.println (String.ofList (List.replicate 75000 'A'))" },
                Check.Test, default);
            throw new InvalidOperationException("Oversize output accepted.");
        }
        catch (InvalidDataException e) when (e.Message.Contains("64 KiB")) { }
        using var stop = new CancellationTokenSource();
        var running = Task.Run(() => Runner.Execute(tools, lean with { Source = "def main : IO Unit := IO.sleep 20000" },
            Check.Test, stop.Token));
        Thread.Sleep(1500);
        clock.Restart();
        stop.Cancel();
        try
        {
            running.GetAwaiter().GetResult();
            throw new InvalidOperationException("Cancellation failed.");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        timings["cancel_ms"] = clock.ElapsedMilliseconds;
        Run(rattle, Check.Proof, true, "13 source obligations checked");
        return timings;
    }
}
