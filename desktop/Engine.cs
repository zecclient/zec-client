using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ZecClient;

// Exactly one in-flight command. The Rust process owns every approval and file.
sealed class Engine : IDisposable
{
    private Process? child;

    public void Open()
    {
        var info = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "zec-lab.exe"))
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = AppContext.BaseDirectory
        };
        info.Environment["RAYON_NUM_THREADS"] = "4";
        info.Environment["PATH"] = Environment.SystemDirectory;
        child = Process.Start(info) ?? throw new IOException();
    }

    public async Task<JsonElement> Run(string line, Action<string> progress)
    {
        if (child == null || child.HasExited || line.Contains('\r') || line.Contains('\n'))
            throw new IOException();
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await child.StandardInput.WriteLineAsync(line);
        for (int i = 0; i < 6; i++)
        {
            var text = await child.StandardOutput.ReadLineAsync(limit.Token) ?? throw new IOException();
            using var doc = JsonDocument.Parse(text);
            var item = doc.RootElement;
            if (item.GetProperty("event").GetString() != "progress") return item.Clone();
            progress(item.GetProperty("stage").GetString()!);
        }
        throw new IOException();
    }

    public void Dispose()
    {
        if (child == null) return;
        try
        {
            if (!child.HasExited)
            {
                child.StandardInput.Close();
                if (!child.WaitForExit(1200)) child.Kill();
            }
        }
        catch (InvalidOperationException) { }
        catch (IOException) { }
        finally { child.Dispose(); child = null; }
    }
}
