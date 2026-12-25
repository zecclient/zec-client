using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace ZecPlayground;

internal sealed class CompilerSet : IDisposable
{
    private readonly string root;
    private readonly FileSystemWatcher tree;
    private readonly FileSystemWatcher content;
    private readonly CancellationTokenSource changed = new();
    internal CancellationToken Changed => changed.Token;
    internal string Digest { get; } = Assembly.GetExecutingAssembly()
        .GetCustomAttributes<AssemblyMetadataAttribute>().Single(x => x.Key == "CompilerDigest").Value ?? "";
    internal string Compiler(bool lean) => Path.Combine(root, "bin", lean ? "lean.exe" : "rattlec.exe");

    internal CompilerSet() : this(Path.Combine(AppContext.BaseDirectory, "runtime")) { }

    internal CompilerSet(string directory)
    {
        root = directory;
        tree = new(directory) {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Security
        };
        tree.Changed += (_, _) => Invalidate();
        tree.Created += (_, _) => Invalidate();
        tree.Deleted += (_, _) => Invalidate();
        tree.Renamed += (_, _) => Invalidate();
        tree.Error += (_, _) => Invalidate();
        tree.EnableRaisingEvents = true;
        // Windows can finish applying directory timestamps after a tree has been published.
        // Keep file writes separate from names and permissions, which always invalidate.
        content = new(directory) {
            IncludeSubdirectories = true, InternalBufferSize = 65536,
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size
        };
        content.Changed += (_, e) =>
        {
            try
            {
                var kind = File.GetAttributes(e.FullPath) & (FileAttributes.Directory | FileAttributes.ReparsePoint);
                if (kind == FileAttributes.Directory) return;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            Invalidate();
        };
        content.Error += (_, _) => Invalidate();
        content.EnableRaisingEvents = true;
    }

    private void Invalidate()
    {
        try { changed.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private IEnumerable<string> Files(DirectoryInfo parent)
    {
        if ((parent.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Linked tool directories are forbidden.");
        foreach (var entry in parent.EnumerateFileSystemInfos())
        {
            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Linked tools are forbidden.");
            if (entry is DirectoryInfo dir)
            {
                foreach (var child in Files(dir)) yield return child;
            }
            else yield return Path.GetRelativePath(root, entry.FullName).Replace('\\', '/');
        }
    }

    // Match the build-time path and content digest. Only check once per editor session.
    internal void Verify(CancellationToken stop)
    {
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var paths = Files(new DirectoryInfo(root)).Order(StringComparer.Ordinal).ToArray();
        var hashes = new byte[paths.Length][];
        using var token = CancellationTokenSource.CreateLinkedTokenSource(stop, Changed);
        var options = new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = token.Token };
        Parallel.For(0, paths.Length, options, i =>
        {
            using var file = File.OpenRead(Path.Combine(root, paths[i]));
            hashes[i] = SHA256.HashData(file);
        });
        for (int i = 0; i < paths.Length; i++)
        {
            digest.AppendData(Encoding.UTF8.GetBytes(paths[i] + "\0"));
            digest.AppendData(hashes[i]);
        }
        if (!Convert.ToHexString(digest.GetHashAndReset()).Equals(Digest, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Toolchain changed. Rebuild the playground.");
        Changed.ThrowIfCancellationRequested();
        Verified = true;
    }

    internal bool Verified { get; private set; }

    public void Dispose()
    {
        tree.Dispose();
        content.Dispose();
        changed.Cancel();
        changed.Dispose();
    }
}
