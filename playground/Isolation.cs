using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;
using static ZecPlayground.Native;

namespace ZecPlayground;

internal sealed class Isolation : IDisposable
{
    private readonly nint sid;
    private readonly string profile = "ZecClient.ProofRunner." + Guid.NewGuid().ToString("N");
    internal SecurityIdentifier Identity { get; }
    // Both libuv startup and the Rust process launcher require system registry access.
    private static readonly SecurityIdentifier RegistryRead = GetRegistrySid();

    private static SecurityIdentifier GetRegistrySid()
    {
        Require(DeriveCapabilitySidsFromName("registryRead", out var groups, out var g, out var sids, out var n));
        try
        {
            if (n != 1) throw new InvalidOperationException("Expected a single registry SID.");
            return new SecurityIdentifier(Marshal.ReadIntPtr(sids));
        }
        finally
        {
            for (int i=0; i<g; i++) LocalFree(Marshal.ReadIntPtr(groups, i * 8));
            for (int i=0; i<n; i++) LocalFree(Marshal.ReadIntPtr(sids, i * 8));
            LocalFree(groups);
            LocalFree(sids);
        }
    }

    internal Isolation()
    {
        Marshal.ThrowExceptionForHR(CreateAppContainerProfile(profile, "ZEC Client", "Temporary compiler isolation", 0, 0, out sid));
        Identity = new SecurityIdentifier(sid);
    }

    internal string Scratch()
    {
        Marshal.ThrowExceptionForHR(GetAppContainerFolderPath(Identity.Value, out var path));
        if (!Directory.Exists(path)) throw new IOException("Sandbox storage unavailable.");
        return path;
    }

    internal void ReadOnlyDirectory(DirectoryInfo folder)
    {
        var acl = folder.GetAccessControl();
        acl.AddAccessRule(new FileSystemAccessRule(Identity, FileSystemRights.Read,
            InheritanceFlags.ObjectInherit | InheritanceFlags.ContainerInherit,
            PropagationFlags.None, AccessControlType.Allow));
        folder.SetAccessControl(acl);
    }

    private void CheckToken(nint process)
    {
        Require(OpenProcessToken(process, 10, out var token));
        using (token)
        {
            var buffer = Marshal.AllocHGlobal(2048);
            try
            {
                foreach (int field in new[] {29, 30, 31})
                {
                    Require(GetTokenInformation(token, field, buffer, 2048, out _), $"Token field {field}");
                    bool valid = field switch
                    {
                        31 => Identity.Equals(new SecurityIdentifier(Marshal.ReadIntPtr(buffer))),
                        30 => Marshal.ReadInt32(buffer) == 1 && RegistryRead.Equals(new SecurityIdentifier(Marshal.ReadIntPtr(buffer, 8))),
                        _ => Marshal.ReadInt32(buffer) == 1
                    };
                    if (!valid) throw new InvalidOperationException($"Incorrect sandbox token field {field}.");
                }
                Require(DuplicateToken(token, 1, out var copy));
                using (copy)
                {
                    bool CanRead(string name)
                    {
                        var acl = new RawSecurityDescriptor($"O:SYG:SYD:(A;;0x1;;;WD)(A;;0x1;;;{name})");
                        var raw = new byte[acl.BinaryLength];
                        acl.GetBinaryForm(raw, 0);
                        int length = 2048;
                        Require(AccessCheck(raw, copy, 1, [1, 2, 4, 7], buffer, ref length, out _, out bool allowed));
                        return allowed;
                    }
                    bool all = CanRead("S-1-15-2-1"), restricted = CanRead("S-1-15-2-2");
                    if (all || !restricted || !CanRead(Identity.Value))
                        throw new InvalidOperationException("Restricted application token required.");
                }
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
    }

    internal record Result(int Code, string Output, long PeakBytes);

    internal Result Run(string executable, string arguments, string dir, string temp,
        CancellationToken stop)
    {
        using var job = CreateJobObjectW(0, null);
        Require(!job.IsInvalid);
        using var output = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
        using var input = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
        var handles = new[] {input.ClientSafePipeHandle.DangerousGetHandle(), output.ClientSafePipeHandle.DangerousGetHandle()};
        var storage = new List<nint>();
        nint Allocate(int size)
        {
            var ptr = Marshal.AllocHGlobal(size);
            storage.Add(ptr);
            return ptr;
        }
        nint attributes = 0;
        try
        {
            var limits = new Limits {
                JobTime = TimeSpan.FromSeconds(20).Ticks, JobMemory = 1536 * 1024 * 1024, Processes = 6,
                // JOB_TIME | ACTIVE_PROCESS | JOB_MEMORY | KILL_ON_JOB_CLOSE.
                Flags = 0x4 | 0x8 | 0x200 | 0x2000
            };
            int length = Marshal.SizeOf<Limits>();
            var buffer = Allocate(length);
            Marshal.StructureToPtr(limits, buffer, false);
            Require(SetInformationJobObject(job, 9, buffer, length));
            Marshal.WriteInt32(buffer, 0xff);
            Require(SetInformationJobObject(job, 4, buffer, 4));

            nuint size = 0;
            InitializeProcThreadAttributeList(0, 4, 0, ref size);
            var list = Allocate(checked((int)size));
            Require(InitializeProcThreadAttributeList(list, 4, 0, ref size));
            attributes = list;
            void Attribute(nuint key, nint value, int bytes) =>
                Require(UpdateProcThreadAttribute(list, 0, key, value, (nuint)bytes, 0, 0));
            var capabilities = Allocate(24);
            Marshal.WriteIntPtr(capabilities, sid);
            var cap = Allocate(16);
            var bytesSid = new byte[RegistryRead.BinaryLength];
            RegistryRead.GetBinaryForm(bytesSid, 0);
            var id = Allocate(bytesSid.Length);
            Marshal.Copy(bytesSid, 0, id, bytesSid.Length);
            Marshal.WriteIntPtr(cap, id);
            Marshal.WriteInt64(cap, 8, 4);
            Marshal.WriteIntPtr(capabilities, 8, cap);
            Marshal.WriteInt64(capabilities, 16, 1);
            Attribute(0x20009, capabilities, 24); // Registry reads for runtime initialization only.
            var policy = Allocate(4);
            Marshal.WriteInt32(policy, 1);
            Attribute(0x2000f, policy, 4); // Opt out of ALL APPLICATION PACKAGES.
            var pipes = Allocate(16);
            Marshal.Copy(handles, 0, pipes, 2);
            Attribute(0x20002, pipes, 16); // Only the two child pipe handles.
            var group = Allocate(8);
            Marshal.WriteIntPtr(group, job.DangerousGetHandle());
            Attribute(0x2000d, group, 8); // Assign the job at creation.
            var start = new Startup {
                Size = Marshal.SizeOf<Startup>(), Input = handles[0], Output = handles[1],
                Error = handles[1], Flags = 0x100, Attributes = list
            };
            string root = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string bin = Path.GetDirectoryName(executable)!;
            string env = $"APPDATA={temp}\0LOCALAPPDATA={temp}\0PATH={bin};{root}\\System32\0SystemRoot={root}\0TEMP={temp}\0TMP={temp}\0USERPROFILE={temp}\0WINDIR={root}\0\0";
            var command = new StringBuilder($"\"{executable}\" {arguments}");
            stop.ThrowIfCancellationRequested();
            // Suspended until the restricted token and identity have been inspected.
            Require(CreateProcessW(executable, command, 0, 0, true, 0x08080404, env, dir, ref start, out var info));
            using var process = new SafeFileHandle(info.Process, true);
            using var thread = new SafeFileHandle(info.Thread, true);
            output.DisposeLocalCopyOfClientHandle();
            input.DisposeLocalCopyOfClientHandle();
            input.Dispose();
            CheckToken(info.Process);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
            deadline.CancelAfter(TimeSpan.FromSeconds(30));
            using var cancel = deadline.Token.Register(() => TerminateJobObject(job, 1));
            stop.ThrowIfCancellationRequested();
            Require(ResumeThread(thread) != uint.MaxValue);
            using var text = new MemoryStream();
            var bytes = new byte[4096];
            int read;
            while ((read = output.Read(bytes)) > 0)
            {
                if (text.Length + read > 65536) throw new InvalidDataException("Compiler output exceeded 64 KiB.");
                text.Write(bytes, 0, read);
            }
            Require(WaitForSingleObject(process, 31000) == 0);
            stop.ThrowIfCancellationRequested();
            if (deadline.IsCancellationRequested) throw new TimeoutException("Compiler exceeded 30 seconds.");
            Require(GetExitCodeProcess(process, out int result));
            Require(QueryInformationJobObject(job, 9, buffer, length, 0));
            long peak = (long)Marshal.PtrToStructure<Limits>(buffer).PeakJob;
            var log = Encoding.UTF8.GetString(text.GetBuffer(), 0, (int)text.Length)
                .Replace(temp, "<scratch>", StringComparison.OrdinalIgnoreCase)
                .Replace(dir, "<source>", StringComparison.OrdinalIgnoreCase)
                .Replace(bin, "<tools>", StringComparison.OrdinalIgnoreCase);
            return new Result(result, log, peak);
        }
        finally
        {
            if (attributes != 0) DeleteProcThreadAttributeList(attributes);
            foreach (var ptr in storage) Marshal.FreeHGlobal(ptr);
        }
    }

    public void Dispose()
    {
        FreeSid(sid);
        Marshal.ThrowExceptionForHR(DeleteAppContainerProfile(profile));
    }
}
