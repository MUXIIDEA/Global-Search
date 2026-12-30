using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace FocusSearch.Core.Interop;

/// <summary>
/// Win32 互操作声明。索引层需要的 USN Journal 与卷句柄能力。
/// </summary>
internal static class NativeMethods
{
    internal const uint GENERIC_READ = 0x80000000;
    internal const uint FILE_SHARE_READ = 0x00000001;
    internal const uint FILE_SHARE_WRITE = 0x00000002;
    internal const uint FILE_SHARE_DELETE = 0x00000004;
    internal const uint OPEN_EXISTING = 3;
    internal const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
    internal const uint FILE_ATTRIBUTE_DIRECTORY = 0x00000010;

    // CTL_CODE(FILE_DEVICE_FILE_SYSTEM=9, Function, Method, Access)
    // FSCTL_ENUM_USN_DATA: Function=44, METHOD_NEITHER(3), FILE_ANY_ACCESS(0)
    internal const uint FSCTL_ENUM_USN_DATA = 0x000900B3;
    // FSCTL_READ_USN_JOURNAL: Function=46, METHOD_NEITHER(3)
    internal const uint FSCTL_READ_USN_JOURNAL = 0x000900BB;
    // FSCTL_QUERY_USN_JOURNAL: Function=61, METHOD_BUFFERED(0)
    internal const uint FSCTL_QUERY_USN_JOURNAL = 0x000900F4;

    internal const uint USN_REASON_FILE_CREATE = 0x00000100;
    internal const uint USN_REASON_FILE_DELETE = 0x00000200;
    internal const uint USN_REASON_RENAME_OLD_NAME = 0x00001000;
    internal const uint USN_REASON_RENAME_NEW_NAME = 0x00002000;
    internal const uint USN_REASON_DATA_EXTEND = 0x00000002;
    internal const uint USN_REASON_DATA_TRUNCATION = 0x00000004;
    internal const uint USN_REASON_CLOSE = 0x80000000;

    internal const int ERROR_HANDLE_EOF = 38;
    internal const int ERROR_JOURNAL_ENTRY_DELETED = 1181;
    internal const int ERROR_INVALID_FUNCTION = 1;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        IntPtr lpInBuffer,
        uint nInBufferSize,
        IntPtr lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool CloseHandle(IntPtr hObject);

    [StructLayout(LayoutKind.Sequential)]
    internal struct MFT_ENUM_DATA_V0
    {
        public ulong StartFileReferenceNumber;
        public long LowUsn;
        public long HighUsn;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct READ_USN_JOURNAL_DATA_V0
    {
        public long StartUsn;
        public uint ReasonMask;
        public uint ReturnOnlyOnClose;
        public long Timeout;
        public ulong BytesToWaitFor;
        public ulong UsnJournalId;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct USN_JOURNAL_DATA_V0
    {
        public ulong UsnJournalId;
        public long FirstUsn;
        public long NextUsn;
        public long LowestValidUsn;
        public long MaxUsn;
        public ulong MaximumSize;
        public ulong AllocationDelta;
    }
}
