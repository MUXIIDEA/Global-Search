namespace FocusSearch.Core.Index;

/// <summary>
/// 一条索引条目。刻意不保存完整路径：路径由父目录 FRN 链在命中后按需还原，
/// 这样 100 万文件规模下内存占用可控（目标 120MB 内）。
/// </summary>
public readonly struct IndexEntry
{
    public IndexEntry(ulong frn, ulong parentFrn, string name, bool isDirectory)
    {
        Frn = frn;
        ParentFrn = parentFrn;
        Name = name;
        IsDirectory = isDirectory;
    }

    public ulong Frn { get; }
    public ulong ParentFrn { get; }
    public string Name { get; }
    public bool IsDirectory { get; }
}

/// <summary>索引状态，用于设置页与日志。</summary>
public enum IndexState
{
    NotStarted,
    Building,
    Ready,
    Degraded,
    Failed
}

/// <summary>索引规模与健康信息。</summary>
public sealed class IndexStatistics
{
    public long FileCount { get; set; }
    public long DirectoryCount { get; set; }
    public long MemoryEstimateBytes { get; set; }
    public IndexState State { get; set; } = IndexState.NotStarted;
    public string Mode { get; set; } = "未启动";
    public string? Message { get; set; }
    public DateTime? LastFullBuild { get; set; }
    public DateTime? LastIncremental { get; set; }
    public List<string> Volumes { get; } = new();
}
