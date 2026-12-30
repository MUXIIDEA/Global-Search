using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using FocusSearch.Core.Interop;
using FocusSearch.Core.Text;

namespace FocusSearch.Core.Index;

/// <summary>索引命中项。</summary>
public sealed class IndexHit
{
    public required string Name { get; init; }
    public required string FullPath { get; init; }
    public required bool IsDirectory { get; init; }
    public required int EntryIndex { get; init; }
}

/// <summary>
/// 文件索引（FR-08、第七章第四节）。
/// 主方案：NTFS USN Journal 全量枚举 + 增量更新（需管理员权限）。
/// 降级方案：目录遍历（普通权限，可覆盖用户可读目录）。
/// 存储刻意只保留名称与父目录引用，路径在命中后按父链还原，以控制内存。
/// </summary>
public sealed class FileIndex : IDisposable
{
    private readonly struct EntryKey : IEquatable<EntryKey>
    {
        public EntryKey(int volume, ulong frn)
        {
            Volume = volume;
            Frn = frn;
        }

        public int Volume { get; }
        public ulong Frn { get; }

        public bool Equals(EntryKey other) => Volume == other.Volume && Frn == other.Frn;
        public override bool Equals(object? obj) => obj is EntryKey k && Equals(k);
        public override int GetHashCode() => HashCode.Combine(Volume, Frn);
    }

    private const byte FlagDirectory = 1;
    private const byte FlagAlive = 2;
    private const byte FlagHasChinese = 4;

    // 平行数组存储，避免每条一个对象头的开销
    private ulong[] _frn = new ulong[1024];
    private ulong[] _parentFrn = new ulong[1024];
    private string[] _names = new string[1024];
    private byte[] _flags = new byte[1024];
    private int[] _volumes = new int[1024];
    private int _count;

    private readonly Dictionary<EntryKey, int> _keyToIndex = new();
    private readonly ConcurrentDictionary<string, string> _pinyinCache = new();

    /// <summary>
    /// 索引数据的读写闸门。检索（读）与增量更新 / 重建（写）必须互斥：
    /// <see cref="_keyToIndex"/> 是普通 Dictionary，早先检索线程与 20 秒一次的增量线程
    /// 会同时读写它，轻则本次文件结果被吞掉，重则字典结构损坏、进程崩溃。
    /// 读锁可并发，打字时连发多次检索不会被串行化。
    /// </summary>
    private readonly ReaderWriterLockSlim _dataLock = new(LockRecursionPolicy.NoRecursion);

    /// <summary>
    /// 已被删除的目录 FRN。USN 增量日志对"删目录"只给目录本身一条记录，子项要等全量重建才消失；
    /// 这里记下删过的目录，路径还原时据此判定"父目录已经没了"的幽灵条目。
    /// </summary>
    private readonly HashSet<ulong> _deletedDirs = new();
    private const int MaxDeletedDirs = 4096;

    private readonly List<string> _volumeRoots = new();
    private readonly List<UsnJournalReader> _readers = new();
    private readonly List<long> _lastUsn = new();
    private readonly List<ulong> _journalIds = new();

    private readonly object _buildGate = new();
    private CancellationTokenSource? _cts;
    private Task? _buildTask;
    private CancellationTokenSource? _watcherCts;

    public IndexStatistics Statistics { get; } = new();

    /// <summary>排除目录（来自设置）。</summary>
    public List<string> ExcludedDirectories { get; set; } = new();

    /// <summary>索引根目录；为空表示所有本地固定盘。</summary>
    public List<string> IndexRoots { get; set; } = new();

    /// <summary>索引是否已可用于检索。</summary>
    public bool IsReady => Statistics.State is IndexState.Ready or IndexState.Degraded;

    /// <summary>清空全部索引数据，用于重建。</summary>
    public void Reset()
    {
        // 先让正在进行的构建停下来，避免与清空动作竞争
        try { _cts?.Cancel(); } catch (ObjectDisposedException) { /* 忽略 */ }
        try
        {
            _buildTask?.Wait(TimeSpan.FromSeconds(5));
        }
        catch (Exception)
        {
            // 构建任务被取消时可能抛异常，忽略
        }

        lock (_buildGate)
        {
            _dataLock.EnterWriteLock();
            try
            {
                _count = 0;
                _keyToIndex.Clear();
                _deletedDirs.Clear();
                _pinyinCache.Clear();
                _frn = new ulong[1024];
                _parentFrn = new ulong[1024];
                _names = new string[1024];
                _flags = new byte[1024];
                _volumes = new int[1024];

                foreach (var reader in _readers)
                {
                    try { reader.Dispose(); } catch { /* 忽略 */ }
                }
                _readers.Clear();
                _lastUsn.Clear();
                _journalIds.Clear();
                _volumeRoots.Clear();

                Statistics.FileCount = 0;
                Statistics.DirectoryCount = 0;
                Statistics.MemoryEstimateBytes = 0;
                Statistics.State = IndexState.NotStarted;
            }
            finally
            {
                _dataLock.ExitWriteLock();
            }
        }
    }

    // ———————————————————————————— 构建 ————————————————————————————

    /// <summary>后台启动索引构建；已就绪则忽略。</summary>
    public void StartBuild()
    {
        lock (_buildGate)
        {
            if (_buildTask is not null && !_buildTask.IsCompleted) return;
            _cts?.Dispose();
            _cts = new CancellationTokenSource();
            _buildTask = Task.Run(() => BuildAsync(_cts.Token), _cts.Token);
        }
    }

    public void StopBuild()
    {
        try
        {
            _cts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 已经释放过，忽略
        }
    }

    private void BuildAsync(CancellationToken ct)
    {
        try
        {
            Statistics.State = IndexState.Building;
            Statistics.Message = "正在建立索引…";
            var sw = Stopwatch.StartNew();

            var volumes = ResolveVolumes();
            Statistics.Volumes.Clear();
            Statistics.Volumes.AddRange(volumes);

            var usedUsn = false;
            foreach (var volume in volumes)
            {
                ct.ThrowIfCancellationRequested();
                var volumeIndex = _volumeRoots.Count;
                _volumeRoots.Add(volume);

                if (TryBuildFromUsn(volume, volumeIndex, ct))
                {
                    usedUsn = true;
                }
                else
                {
                    BuildFromDirectoryScan(volume, volumeIndex, ct);
                }
            }

            UpdateStatistics(BuildModeText(usedUsn, volumes));
            Statistics.State = usedUsn ? IndexState.Ready : IndexState.Degraded;
            Statistics.LastFullBuild = DateTime.Now;
            Statistics.Message = $"索引完成，用时 {sw.Elapsed.TotalSeconds:F1}s" +
                                 (_lastUsnError is null ? string.Empty : $"（USN 未启用：{_lastUsnError}）");
        }
        catch (OperationCanceledException)
        {
            Statistics.State = IndexState.NotStarted;
            Statistics.Message = "索引已取消";
        }
        catch (Exception ex)
        {
            Statistics.State = IndexState.Failed;
            Statistics.Message = $"索引失败：{ex.Message}";
        }
    }

    private static string BuildModeText(bool usedUsn, List<string> volumes)
    {
        if (usedUsn) return "USN Journal 增量索引";

        var hasVolumeRoot = volumes.Any(v =>
        {
            var n = v.TrimEnd('\\');
            return n.Length == 2 && n[1] == ':';
        });

        return hasVolumeRoot
            ? "目录扫描索引（未获得管理员权限，已降级）"
            : "目录扫描索引（指定目录不是卷根，未使用 USN）";
    }

    private List<string> ResolveVolumes()
    {
        var result = new List<string>();

        if (IndexRoots.Count > 0)
        {
            foreach (var root in IndexRoots)
            {
                if (Directory.Exists(root)) result.Add(root);
            }
            if (result.Count > 0) return result;
        }

        foreach (var drive in DriveInfo.GetDrives())
        {
            if (!drive.IsReady) continue;
            if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable)) continue;
            // 可移动盘不建索引，避免每次插入都全量扫描
            if (drive.DriveType == DriveType.Removable) continue;
            result.Add(drive.RootDirectory.FullName);
        }

        return result;
    }

    private bool TryBuildFromUsn(string volumeRoot, int volumeIndex, CancellationToken ct)
    {
        // USN 日志只能按卷打开：非卷根路径（例如用户指定的具体目录）一律走目录扫描
        var normalized = volumeRoot.TrimEnd('\\');
        if (normalized.Length != 2 || normalized[1] != ':') return false;

        UsnJournalReader? reader = null;
        try
        {
            reader = new UsnJournalReader(volumeRoot);
            var journal = reader.QueryJournal();
            if (journal is null)
            {
                _lastUsnError = "卷上没有活动的 USN 日志";
                return false;
            }

            var lastUsn = 0L;
            var ok = reader.EnumerateAll(record =>
            {
                AddOrUpdate(volumeIndex, record.FileReferenceNumber, record.ParentFileReferenceNumber,
                    record.Name, record.IsDirectory);
            }, out lastUsn, ct);

            if (!ok)
            {
                _lastUsnError = reader.LastError ?? "枚举 MFT 失败";
                return false;
            }

            _lastUsnError = null;
            _readers.Add(reader);
            _lastUsn.Add(lastUsn);
            _journalIds.Add(journal.Value.UsnJournalId);
            reader = null; // 交给列表托管
            return true;
        }
        catch (Exception ex)
        {
            _lastUsnError = ex.Message;
            return false;
        }
        finally
        {
            reader?.Dispose();
        }
    }

    private string? _lastUsnError;

    private void BuildFromDirectoryScan(string root, int volumeIndex, CancellationToken ct)
    {
        var stack = new Stack<(string Path, ulong SyntheticFrn)>();
        var nextFrn = (ulong)1;
        stack.Push((root, 0));

        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (dir, parentFrn) = stack.Pop();

            if (IsExcluded(dir)) continue;

            IEnumerable<string> entries;
            try
            {
                entries = Directory.EnumerateFileSystemEntries(dir);
            }
            catch (Exception)
            {
                continue; // 无权限或已被删除
            }

            foreach (var entry in entries)
            {
                ct.ThrowIfCancellationRequested();

                var name = Path.GetFileName(entry);
                if (string.IsNullOrEmpty(name)) continue;

                var isDir = Directory.Exists(entry);
                var frn = nextFrn++;

                AddOrUpdate(volumeIndex, frn, parentFrn, name, isDir);

                if (isDir && !IsExcluded(entry))
                {
                    stack.Push((entry, frn));
                }
            }
        }
    }

    private bool IsExcluded(string path)
    {
        foreach (var ex in ExcludedDirectories)
        {
            if (string.IsNullOrWhiteSpace(ex)) continue;

            // 必须按目录边界比较：排除 C:\Temp 不该把 C:\Temporary 一起排掉
            var trimmed = ex.TrimEnd('\\');
            if (trimmed.Length == 0) continue;
            if (path.Equals(trimmed, StringComparison.OrdinalIgnoreCase)) return true;
            if (path.StartsWith(trimmed + "\\", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private void AddOrUpdate(int volume, ulong frn, ulong parentFrn, string name, bool isDirectory)
    {
        var flags = (byte)(FlagAlive | (isDirectory ? FlagDirectory : 0));
        // 中文标记在入库时算一次，避免每次查询都扫一遍名称
        if (PinyinUtil.ContainsChinese(name)) flags |= FlagHasChinese;

        _dataLock.EnterWriteLock();
        try
        {
            var key = new EntryKey(volume, frn);

            // 目录被重新创建（或改名后以新名字回来）时，把它从"已删除目录"里摘掉，
            // 否则同号 FRN 被复用时子项会被误判成幽灵条目
            if (isDirectory && _deletedDirs.Count > 0) _deletedDirs.Remove(frn);

            if (_keyToIndex.TryGetValue(key, out var existing))
            {
                _names[existing] = name;
                _parentFrn[existing] = parentFrn;
                _flags[existing] = flags;
                return;
            }

            if (_count == _frn.Length)
            {
                Grow();
            }

            var index = _count++;
            _frn[index] = frn;
            _parentFrn[index] = parentFrn;
            _names[index] = name;
            _flags[index] = flags;
            _volumes[index] = volume;
            _keyToIndex[key] = index;
        }
        finally
        {
            _dataLock.ExitWriteLock();
        }
    }

    private void Remove(int volume, ulong frn)
    {
        _dataLock.EnterWriteLock();
        try
        {
            var key = new EntryKey(volume, frn);
            if (_keyToIndex.Remove(key, out var index))
            {
                // 目录删除不会连带删掉子项记录，记下这个 FRN，路径还原时据此剔除幽灵条目
                if ((_flags[index] & FlagDirectory) != 0) RememberDeletedDir(frn);
                _flags[index] = 0;
            }
        }
        finally
        {
            _dataLock.ExitWriteLock();
        }
    }

    private void RememberDeletedDir(ulong frn)
    {
        if (_deletedDirs.Count >= MaxDeletedDirs) _deletedDirs.Clear();
        _deletedDirs.Add(frn);
    }

    private void Grow()
    {
        var newSize = _frn.Length * 2;
        Array.Resize(ref _frn, newSize);
        Array.Resize(ref _parentFrn, newSize);
        Array.Resize(ref _names, newSize);
        Array.Resize(ref _flags, newSize);
        Array.Resize(ref _volumes, newSize);
    }

    // ———————————————————————————— 增量更新 ————————————————————————————

    /// <summary>启动增量监听（仅 USN 模式有效）。</summary>
    public void StartIncrementalWatcher()
    {
        if (_watcherCts is not null) return;

        var cts = new CancellationTokenSource();
        _watcherCts = cts;

        _ = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(20), cts.Token).ConfigureAwait(false);
                    ApplyIncremental(cts.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception)
                {
                    // 增量失败不影响已有索引
                }
            }
        });
    }

    private void ApplyIncremental(CancellationToken ct)
    {
        // 先把当前卷快照出来：Reset 会清空这几个列表，直接边遍历边用会越界
        UsnJournalReader[] readers;
        long[] lastUsn;
        ulong[] journalIds;

        _dataLock.EnterReadLock();
        try
        {
            readers = _readers.ToArray();
            lastUsn = _lastUsn.ToArray();
            journalIds = _journalIds.ToArray();
        }
        finally
        {
            _dataLock.ExitReadLock();
        }

        for (var v = 0; v < readers.Length; v++)
        {
            var reader = readers[v];
            var startUsn = lastUsn[v];
            var journalId = journalIds[v];

            var ok = reader.ReadDelta(startUsn, journalId, record =>
            {
                const uint deleteReasons = NativeMethods.USN_REASON_FILE_DELETE |
                                           NativeMethods.USN_REASON_RENAME_OLD_NAME;

                if ((record.Reason & deleteReasons) != 0)
                {
                    Remove(v, record.FileReferenceNumber);
                }
                else if ((record.Reason & (NativeMethods.USN_REASON_FILE_CREATE |
                                            NativeMethods.USN_REASON_RENAME_NEW_NAME)) != 0)
                {
                    AddOrUpdate(v, record.FileReferenceNumber, record.ParentFileReferenceNumber,
                        record.Name, record.IsDirectory);
                }
            }, out var nextUsn, ct);

            if (!ok)
            {
                // 日志已失效，标记需要重建
                Statistics.Message = "USN 日志已失效，建议重启后重建索引";
                continue;
            }

            _dataLock.EnterWriteLock();
            try
            {
                if (v < _lastUsn.Count) _lastUsn[v] = nextUsn;
            }
            finally
            {
                _dataLock.ExitWriteLock();
            }
        }

        Statistics.LastIncremental = DateTime.Now;
    }

    // ———————————————————————————— 检索 ————————————————————————————

    /// <summary>
    /// 检索。返回按名称匹配度排序的命中项，limit 控制条数。
    /// 线性扫描按 CPU 核数分片并行，不建倒排，避免百万级条目的额外内存开销。
    /// </summary>
    public List<IndexHit> Search(string keyword, string? typeFilter, string? locationFilter, int limit)
    {
        if (string.IsNullOrWhiteSpace(keyword)) return new List<IndexHit>();

        _dataLock.EnterReadLock();
        try
        {
            return SearchCore(keyword, typeFilter, locationFilter, limit);
        }
        finally
        {
            _dataLock.ExitReadLock();
        }
    }

    private List<IndexHit> SearchCore(string keyword, string? typeFilter, string? locationFilter, int limit)
    {
        var lower = keyword.ToLowerInvariant();
        var needPinyin = ContainsAsciiOnly(lower);

        var hits = new List<(int Index, double Score)>();
        var mergeGate = new object();

        var workers = Math.Max(1, Environment.ProcessorCount);
        var total = _count;

        Parallel.For(0, workers, worker =>
        {
            var start = (int)((long)total * worker / workers);
            var end = (int)((long)total * (worker + 1) / workers);
            var local = new List<(int Index, double Score)>();

            for (var i = start; i < end; i++)
            {
                var flags = _flags[i];
                if ((flags & FlagAlive) == 0) continue;

                var name = _names[i];
                if (name.Length < lower.Length) continue;

                double score;
                var isDir = (flags & FlagDirectory) != 0;

                if (name.Contains(lower, StringComparison.OrdinalIgnoreCase))
                {
                    score = 60;
                    var idx = name.IndexOf(lower, StringComparison.OrdinalIgnoreCase);
                    if (idx == 0) score += 30;
                    score += 10.0 * lower.Length / Math.Max(name.Length, 1);
                }
                else if (needPinyin && (flags & FlagHasChinese) != 0)
                {
                    var initials = _pinyinCache.GetOrAdd(name, static n => PinyinUtil.ToInitials(n));
                    if (!initials.Contains(lower, StringComparison.Ordinal)) continue;
                    score = 50;
                    if (initials.StartsWith(lower, StringComparison.Ordinal)) score += 20;
                }
                else
                {
                    continue;
                }

                if (typeFilter is not null)
                {
                    if (isDir) continue;
                    var ext = Path.GetExtension(name).TrimStart('.');
                    if (!ext.Equals(typeFilter, StringComparison.OrdinalIgnoreCase)) continue;
                }

                local.Add((i, score));
            }

            if (local.Count == 0) return;

            lock (mergeGate)
            {
                hits.AddRange(local);
            }
        });

        // 取前 N，避免对全部命中排序
        var top = hits
            .OrderByDescending(h => h.Score)
            .Take(limit * 4)
            .ToList();

        var results = new List<IndexHit>(top.Count);
        foreach (var (index, _) in top)
        {
            var fullPath = ResolvePath(index);
            if (fullPath is null) continue;

            if (locationFilter is not null &&
                !fullPath.StartsWith(locationFilter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            results.Add(new IndexHit
            {
                Name = _names[index],
                FullPath = fullPath,
                IsDirectory = (_flags[index] & FlagDirectory) != 0,
                EntryIndex = index
            });

            if (results.Count >= limit) break;
        }

        return results;
    }

    private static bool ContainsAsciiOnly(string s)
    {
        foreach (var c in s)
        {
            if (c > 127) return false;
        }
        return true;
    }

    /// <summary>
    /// 按父目录链还原完整路径。
    /// 早先按 index 缓存过目录路径，但目录改名时只会失效它自己，子目录的缓存仍指向旧位置，
    /// 结果是"结果存在、路径不存在"。父链本身很短（一般十级以内），去掉缓存直接回溯更可靠。
    /// </summary>
    private string? ResolvePath(int index)
    {
        var name = _names[index];

        var parentIndex = FindIndex(_volumes[index], _parentFrn[index]);
        string dirPath;

        if (parentIndex < 0)
        {
            var parentFrn = _parentFrn[index];

            // 父目录既不在索引里、又被增量更新标记过删除：这是删目录时留下的子项记录，
            // 路径无从还原，直接丢弃——否则会被拼成 C:\文件名 这种错误路径。
            // 父 FRN 为 0 的是扫描根的直接子项，父 FRN 为卷根 FRN 的是卷根的直接子项，
            // 两者的真实路径就是卷根，照旧回落。
            if (parentFrn != 0 && _deletedDirs.Contains(parentFrn)) return null;

            dirPath = _volumeRoots[_volumes[index]];
        }
        else
        {
            var parentPath = ResolvePath(parentIndex);
            if (parentPath is null) return null;
            dirPath = parentPath;
        }

        return dirPath.EndsWith('\\') ? dirPath + name : dirPath + "\\" + name;
    }

    private int FindIndex(int volume, ulong frn)
    {
        if (frn == 0) return -1;
        return _keyToIndex.TryGetValue(new EntryKey(volume, frn), out var index) ? index : -1;
    }

    private void UpdateStatistics(string mode)
    {
        long files = 0, dirs = 0, bytes = 0;
        for (var i = 0; i < _count; i++)
        {
            if ((_flags[i] & FlagAlive) == 0) continue;
            if ((_flags[i] & FlagDirectory) != 0) dirs++;
            else files++;
            bytes += 8 + 8 + 1 + 4 + (4 + _names[i].Length * 2 + 16); // 数组槽位 + 字符串对象估算
        }

        bytes += _keyToIndex.Count * 32;

        Statistics.FileCount = files;
        Statistics.DirectoryCount = dirs;
        Statistics.MemoryEstimateBytes = bytes;
        Statistics.Mode = mode;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try { _cts?.Cancel(); } catch (ObjectDisposedException) { /* 忽略 */ }
        try { _cts?.Dispose(); } catch (ObjectDisposedException) { /* 忽略 */ }

        // 增量监听线程也要停：早先它是 while(true)，进程退出、重建索引后仍在每 20 秒跑一次
        try { _watcherCts?.Cancel(); } catch (ObjectDisposedException) { /* 忽略 */ }
        try { _watcherCts?.Dispose(); } catch (ObjectDisposedException) { /* 忽略 */ }
        _watcherCts = null;

        foreach (var reader in _readers)
        {
            try { reader.Dispose(); } catch { /* 忽略 */ }
        }
        _readers.Clear();
    }

    private bool _disposed;
}
