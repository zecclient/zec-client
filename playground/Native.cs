using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace ZecPlayground;

internal static class Native
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct Startup
    {
        internal int Size;
        internal nint Reserved, Desktop, Title;
        internal int X, Y, Width, Height, Columns, Rows, Fill, Flags;
        internal ushort Window, ReservedSize;
        internal nint ReservedData, Input, Output, Error, Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ProcessInfo
    {
        internal nint Process, Thread;
        internal int Id, ThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Limits
    {
        internal long ProcessTime, JobTime;
        internal uint Flags;
        internal nuint MinSet, MaxSet;
        internal uint Processes;
        internal nuint Affinity;
        internal uint Priority, Scheduling;
        internal ulong Reads, Writes, Other, BytesRead, BytesWritten, BytesOther;
        internal nuint ProcessMemory, JobMemory, PeakProcess, PeakJob;
    }

    [DllImport("userenv.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
    internal static extern int CreateAppContainerProfile(string name, string label, string description, nint capabilities, int count, out nint sid);
    [DllImport("userenv.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
    internal static extern int DeleteAppContainerProfile(string name);
    [DllImport("userenv.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
    internal static extern int GetAppContainerFolderPath(string sid, [MarshalAs(UnmanagedType.LPWStr)] out string path);
    [DllImport("advapi32.dll")]
    internal static extern nint FreeSid(nint sid);
    [DllImport("kernelbase.dll", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
    internal static extern bool DeriveCapabilitySidsFromName(string name, out nint groups, out int groupCount,
        out nint capabilities, out int count);
    [DllImport("kernel32.dll")]
    internal static extern nint LocalFree(nint data);
    [DllImport("advapi32.dll", SetLastError=true)]
    internal static extern bool OpenProcessToken(nint process, int access, out SafeFileHandle token);
    [DllImport("advapi32.dll", SetLastError=true)]
    internal static extern bool DuplicateToken(SafeFileHandle token, int level, out SafeFileHandle copy);
    [DllImport("advapi32.dll", SetLastError=true)]
    internal static extern bool AccessCheck(byte[] descriptor, SafeFileHandle token, int desired, int[] mapping,
        nint privileges, ref int length, out int granted, out bool allowed);
    [DllImport("advapi32.dll", SetLastError=true)]
    internal static extern bool GetTokenInformation(SafeFileHandle token, int kind, nint buffer, int size, out int needed);
    [DllImport("kernel32.dll", SetLastError=true)]
    internal static extern bool InitializeProcThreadAttributeList(nint list, int count, int flags, ref nuint size);
    [DllImport("kernel32.dll", SetLastError=true)]
    internal static extern bool UpdateProcThreadAttribute(nint list, uint flags, nuint key, nint data, nuint size, nint previous, nint returned);
    [DllImport("kernel32.dll")]
    internal static extern void DeleteProcThreadAttributeList(nint list);
    [DllImport("kernel32.dll", SetLastError=true, CharSet=CharSet.Unicode)]
    internal static extern SafeFileHandle CreateJobObjectW(nint attributes, string? name);
    [DllImport("kernel32.dll", SetLastError=true)]
    internal static extern bool SetInformationJobObject(SafeFileHandle job, int kind, nint buffer, int size);
    [DllImport("kernel32.dll", SetLastError=true)]
    internal static extern bool QueryInformationJobObject(SafeFileHandle job, int kind, nint buffer, int size, nint returned);
    [DllImport("kernel32.dll", SetLastError=true, CharSet=CharSet.Unicode)]
    internal static extern bool CreateProcessW(string application, StringBuilder command, nint processSecurity,
        nint threadSecurity, bool inherit, uint flags, string environment, string dir,
        ref Startup start, out ProcessInfo process);
    [DllImport("kernel32.dll", SetLastError=true)]
    internal static extern uint ResumeThread(SafeFileHandle thread);
    [DllImport("kernel32.dll", SetLastError=true)]
    internal static extern bool TerminateJobObject(SafeFileHandle job, uint status);
    [DllImport("kernel32.dll", SetLastError=true)]
    internal static extern uint WaitForSingleObject(SafeFileHandle process, uint timeout);
    [DllImport("kernel32.dll", SetLastError=true)]
    internal static extern bool GetExitCodeProcess(SafeFileHandle process, out int status);

    internal static void Require(bool ok, [System.Runtime.CompilerServices.CallerArgumentExpression("ok")] string? at=null)
    {
        if (!ok) throw new Win32Exception(Marshal.GetLastWin32Error(), at);
    }
}
