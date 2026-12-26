using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ZecClient;

static class Inspector
{
    // A one-shot executable with no wallet or signing dependency. Arguments never contain input data.
    internal static async Task<JsonElement> Ask(object request, CancellationToken token)
    {
        var info=new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"zec-inspect.exe")) {
            UseShellExecute=false, RedirectStandardInput=true, RedirectStandardOutput=true,
            CreateNoWindow=true, WorkingDirectory=AppContext.BaseDirectory
        };
        info.Environment.Clear();
        info.Environment["SystemRoot"]=Environment.GetEnvironmentVariable("SystemRoot")!;
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(5));
        using var child=Process.Start(info) ?? throw new IOException();
        try
        {
            var input=JsonSerializer.SerializeToUtf8Bytes(request);
            if(input.Length>32768) throw new InvalidDataException();
            await child.StandardInput.BaseStream.WriteAsync(input,limit.Token);
            child.StandardInput.Close();
            var reply=await child.StandardOutput.ReadLineAsync(limit.Token);
            await child.WaitForExitAsync(limit.Token);
            if(child.ExitCode!=0 || reply is null || reply.Length>65536) throw new InvalidDataException();
            using var doc=JsonDocument.Parse(reply);
            if(doc.RootElement.TryGetProperty("error",out _)) throw new InvalidDataException();
            return doc.RootElement.Clone();
        }
        finally { if(!child.HasExited) child.Kill(); }
    }
}
