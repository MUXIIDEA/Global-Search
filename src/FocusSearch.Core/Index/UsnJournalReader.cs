using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using static FocusSearch.Core.Interop.NativeMethods;

namespace FocusSearch.Core.Index;

/// <summary>一条 USN 记录解析后的结果。</summary>
internal readonly struct UsnRecord
{
    public UsnRecord(ulong frn, ulong parentFrn, string name, bool isDirectory, uint reason, long usn)
    {
        FileReferenceNumber = frn;
        ParentFileReferenceNumber = parentFrn;
        Name = name;
        IsDirectory = isDirectory;
        Reason = reason;
        Usn = usn;
    }

    public ulong FileReferenceNumber { get; }
    public ulong ParentFileReferenceNumber { get; }
    public string Name { get; }
    public bool IsDirectory { get; }
    public uint Reason { get; }
    public long Usn { get; }
}

/// <summary>
/// NTFS USN Journal 读取器（第七章第四节推荐的主索引方案）。
/// 全量枚举走 FSCTL_ENUM_USN_DATA，增量走 FSCTL_READ_USN_JOURNAL。
/// 需要管理员权限；非 NTFS 卷或无权限时由上层降级为目录扫描。
/// </summary>
internal sealed class UsnJournalReader : IDisposable
{
    private readonly SafeFileHandle _handle;
    private readonly string _volumeRoot;
    private const int BufferSize = 1 << 20; // 1MB

    public UsnJournalReader(string volumeRoot)
    {
        _volumeRoot = volumeRoot;
        var path = volumeRoot.TrimEnd('\\');
        _handle = CreateFileW(
            @"\\.\" + path,
            GENERIC_READ,
            FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
            IntPtr.Zero,
            OPEN_EXISTING,
            FILE_FLAG_BACKUP_SEMANTICS,
            IntPtr.Zero);

        if (_handle.IsInvalid)
        {
            throw new InvalidOperationException(
                $"无法打开卷 {volumeRoot}，错误码 {Marshal.GetLastWin32Error()}（需要管理员权限）");
        }
    }

    /// <summary>查询日志基本信息；日志不存在时返回 null。</summary>
    public USN_JOURNAL_DATA_V0? QueryJournal()
    {
        var data = default(USN_JOURNAL_DATA_V0);
        var size = Marshal.SizeOf<USN_JOURNAL_DATA_V0>();
        var ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(data, ptr, false);
            var ok = DeviceIoControl(_handle, FSCTL_QUERY_USN_JOURNAL,
                IntPtr.Zero, 0, ptr, (uint)size, out _, IntPtr.Zero);
            if (!ok) return null;
            return Marshal.PtrToStructure<USN_JOURNAL_DATA_V0>(ptr);
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    /// <summary>全量枚举 MFT。回调每条记录；返回是否成功。</summary>
    public bool EnumerateAll(Action<UsnRecord> onRecord, out long lastUsn, CancellationToken ct)
    {
        lastUsn = 0;
        LastError = null;
        var enumData = new MFT_ENUM_DATA_V0
        {
            StartFileReferenceNumber = 0,
            LowUsn = 0,
            HighUsn = long.MaxValue
        };

        var inSize = (uint)Marshal.SizeOf<MFT_ENUM_DATA_V0>();
        var inPtr = Marshal.AllocHGlobal((int)inSize);
        var outPtr = Marshal.AllocHGlobal(BufferSize);
        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();

                Marshal.StructureToPtr(enumData, inPtr, false);
                var ok = DeviceIoControl(_handle, FSCTL_ENUM_USN_DATA,
                    inPtr, inSize, outPtr, BufferSize, out var returned, IntPtr.Zero);

                if (!ok)
                {
                    var err = Marshal.GetLastWin32Error();
                    if (err == ERROR_HANDLE_EOF) return true;
                    LastError = $"DeviceIoControl 失败，错误码 {err}";
                    return false;
                }

                if (returned == 0) return true;

                // 输出缓冲前 8 字节是下一次枚举的起始 FRN
                var nextStart = (ulong)Marshal.ReadInt64(outPtr);
                if (nextStart == enumData.StartFileReferenceNumber)
                {
                    // 游标没有推进，说明这不是一个可枚举的卷，停止以免死循环
                    LastError = "枚举游标未推进";
                    return false;
                }

                enumData.StartFileReferenceNumber = nextStart;
                ParseRecords(outPtr + 8, (int)returned - 8, onRecord, ref lastUsn);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(inPtr);
            Marshal.FreeHGlobal(outPtr);
        }
    }

    /// <summary>最近一次失败原因，便于设置页与日志排查。</summary>
    public string? LastError { get; private set; }

    /// <summary>读取增量变更。startUsn 之后的所有记录。</summary>
    public bool ReadDelta(long startUsn, ulong journalId, Action<UsnRecord> onRecord, out long nextUsn, CancellationToken ct)
    {
        nextUsn = startUsn;
        var readData = new READ_USN_JOURNAL_DATA_V0
        {
            StartUsn = startUsn,
            ReasonMask = 0xFFFFFFFF,
            ReturnOnlyOnClose = 0,
            Timeout = 0,
            BytesToWaitFor = 0,
            UsnJournalId = journalId
        };

        var inSize = (uint)Marshal.SizeOf<READ_USN_JOURNAL_DATA_V0>();
        var inPtr = Marshal.AllocHGlobal((int)inSize);
        var outPtr = Marshal.AllocHGlobal(BufferSize);
        try
        {
            Marshal.StructureToPtr(readData, inPtr, false);
            var ok = DeviceIoControl(_handle, FSCTL_READ_USN_JOURNAL,
                inPtr, inSize, outPtr, BufferSize, out var returned, IntPtr.Zero);

            if (!ok)
            {
                var err = Marshal.GetLastWin32Error();
                // 日志被重建或起点已失效：交给上层做全量重建
                return err is not (ERROR_JOURNAL_ENTRY_DELETED or ERROR_INVALID_FUNCTION);
            }

            if (returned < 8) return true;
            nextUsn = Marshal.ReadInt64(outPtr);
            var dummy = 0L;
            ParseRecords(outPtr + 8, (int)returned - 8, onRecord, ref dummy);
            return true;
        }
        finally
        {
            Marshal.FreeHGlobal(inPtr);
            Marshal.FreeHGlobal(outPtr);
        }
    }

    private static unsafe void ParseRecords(IntPtr buffer, int length, Action<UsnRecord> onRecord, ref long lastUsn)
    {
        var basePtr = (byte*)buffer.ToPointer();
        var offset = 0;

        while (offset + 60 <= length)
        {
            var recordPtr = basePtr + offset;
            var recordLength = *(int*)recordPtr;
            if (recordLength <= 0 || offset + recordLength > length) break;

            var majorVersion = *(short*)(recordPtr + 4);
            if (majorVersion == 2)
            {
                var frn = *(ulong*)(recordPtr + 8);
                var parentFrn = *(ulong*)(recordPtr + 16);
                var usn = *(long*)(recordPtr + 24);
                var reason = *(uint*)(recordPtr + 40);
                var attributes = *(uint*)(recordPtr + 52);
                var nameLength = *(short*)(recordPtr + 56);
                var nameOffset = *(short*)(recordPtr + 58);

                if (nameLength > 0 && nameOffset + nameLength <= recordLength)
                {
                    var name = Marshal.PtrToStringUni(
                        (IntPtr)(recordPtr + nameOffset), nameLength / 2) ?? string.Empty;

                    onRecord(new UsnRecord(
                        frn, parentFrn, name,
                        (attributes & FILE_ATTRIBUTE_DIRECTORY) != 0,
                        reason, usn));

                    if (usn > lastUsn) lastUsn = usn;
                }
            }

            offset += recordLength;
        }
    }

    public void Dispose() => _handle.Dispose();
}
