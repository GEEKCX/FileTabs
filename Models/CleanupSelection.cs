using System.IO;

namespace FileTabs;

public enum CleanupCategory
{
    Large,
    Stale,
    Empty,
}

/// <summary>
/// 一次清理扫描的结果和勾选状态。切换门槛只在内存里筛选；
/// 勾选按路径记录，跨分类保留，同一文件只算一次。
/// </summary>
public sealed class CleanupSelection
{
    public const int LargestLimit = 500;
    public const int StaleLimit = 1000;
    public static readonly int[] SizePresetsMb = [10, 100, 1024];
    public static readonly int[] AgePresetsDays = [90, 365, 730];

    private readonly List<CleanupEntry> _large;
    private readonly List<CleanupEntry> _stale;
    private readonly List<CleanupEntry> _empty;
    private readonly Dictionary<long, CleanupTotal> _sizeTotals;
    private readonly Dictionary<int, CleanupTotal> _ageTotals;
    private readonly Dictionary<string, CleanupEntry> _selected = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _folders;

    public CleanupSelection(CleanupResult result)
    {
        Result = result;
        _large = result.LargestFiles.ToList();
        _stale = result.StaleFiles.ToList();
        _empty = result.EmptyFolders.ToList();
        _sizeTotals = new Dictionary<long, CleanupTotal>(result.SizeTotals);
        _ageTotals = new Dictionary<int, CleanupTotal>(result.AgeTotals);
        _folders = new HashSet<string>(_empty.Select(entry => entry.Path), StringComparer.OrdinalIgnoreCase);
    }

    public CleanupResult Result { get; }

    public static long ToBytes(int megabytes) => megabytes * 1024L * 1024L;

    public static CleanupOptions CreateOptions(bool recursive, bool includeHidden)
        => new(recursive, includeHidden, LargestLimit, AgePresetsDays.Min(), StaleLimit)
        {
            CollapseEmptyFolders = true,
            SizeThresholds = SizePresetsMb.Select(ToBytes).ToArray(),
            AgeThresholds = AgePresetsDays,
        };

    public static string SizeLabel(int megabytes)
        => megabytes >= 1024 ? $"{megabytes / 1024} GB" : $"{megabytes} MB";

    public static string AgeLabel(int days)
        => days % 365 == 0 ? $"{days / 365} 年" : $"{days} 天";

    public List<CleanupEntry> Entries(CleanupCategory category, int sizeMb, int ageDays) => category switch
    {
        CleanupCategory.Large => _large.Where(entry => entry.Size >= ToBytes(sizeMb)).ToList(),
        CleanupCategory.Stale => _stale.Where(entry => IsOlder(entry, ageDays)).ToList(),
        _ => _empty.ToList(),
    };

    /// <summary>完整数量和体积，包含超出列表上限的部分。</summary>
    public CleanupTotal Total(CleanupCategory category, int sizeMb, int ageDays) => category switch
    {
        CleanupCategory.Large => _sizeTotals.GetValueOrDefault(ToBytes(sizeMb)),
        CleanupCategory.Stale => _ageTotals.GetValueOrDefault(ageDays),
        _ => new CleanupTotal(_empty.Count, 0),
    };

    public CleanupCategory FirstNonEmpty(int sizeMb, int ageDays)
        => Enum.GetValues<CleanupCategory>().FirstOrDefault(category => Total(category, sizeMb, ageDays).Count > 0);

    private bool IsOlder(CleanupEntry entry, int days)
        => entry.ModifiedAt != DateTime.MinValue && entry.ModifiedAt < Result.ScannedAt.AddDays(-days);

    public bool IsFolder(CleanupEntry entry) => _folders.Contains(entry.Path);

    // ---------- 勾选 ----------

    public IReadOnlyCollection<CleanupEntry> Selected => _selected.Values;

    public CleanupTotal SelectedTotal => new(_selected.Count, _selected.Values.Sum(entry => entry.Size));

    public bool IsSelected(CleanupEntry entry) => _selected.ContainsKey(entry.Path);

    public void SetSelected(CleanupEntry entry, bool selected)
    {
        if (selected) _selected[entry.Path] = entry;
        else _selected.Remove(entry.Path);
    }

    public void ClearSelection() => _selected.Clear();

    /// <summary>已勾选但不在当前列表里的数量。</summary>
    public int HiddenSelectedCount(IEnumerable<CleanupEntry> visible)
        => _selected.Count - visible.Count(IsSelected);

    /// <summary>从所有分类里移除，并扣减各门槛的统计。</summary>
    public void Remove(IEnumerable<CleanupEntry> entries)
    {
        var gone = new Dictionary<string, CleanupEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries) gone[entry.Path] = entry;
        if (gone.Count == 0) return;

        foreach (var entry in gone.Values)
        {
            _selected.Remove(entry.Path);
            if (IsFolder(entry)) continue;
            foreach (var key in _sizeTotals.Keys.ToList())
            {
                if (entry.Size >= key) _sizeTotals[key] = _sizeTotals[key].Minus(entry.Size);
            }
            foreach (var key in _ageTotals.Keys.ToList())
            {
                if (IsOlder(entry, key)) _ageTotals[key] = _ageTotals[key].Minus(entry.Size);
            }
        }
        _large.RemoveAll(entry => gone.ContainsKey(entry.Path));
        _stale.RemoveAll(entry => gone.ContainsKey(entry.Path));
        _empty.RemoveAll(entry => gone.ContainsKey(entry.Path));
    }

    // ---------- 文案 ----------

    public static string Location(CleanupEntry entry)
    {
        var parent = Path.GetDirectoryName(entry.RelativePath);
        var where = string.IsNullOrEmpty(parent) ? "当前目录" : parent;
        return entry.NestedCount > 0 ? $"{where} · 含 {entry.NestedCount} 个下级空文件夹" : where;
    }

    public static string Summary(CleanupTotal total, int hidden)
    {
        if (total.Count == 0) return "勾选要清理的项目";
        var text = $"已选 {total.Count:N0} 项";
        if (total.Size > 0) text += $"，可释放 {FolderInventoryService.FormatSize(total.Size)}";
        if (hidden > 0) text += $"（{hidden:N0} 项不在当前列表）";
        return text;
    }

    public static string Outcome(CleanupTotal removed, int changed, int failed, bool cancelled)
    {
        var parts = new List<string>();
        if (removed.Count > 0)
        {
            parts.Add($"已把 {removed.Count:N0} 项移到回收站"
                + (removed.Size > 0 ? $"（{FolderInventoryService.FormatSize(removed.Size)}）" : ""));
        }
        if (changed > 0) parts.Add($"{changed:N0} 项在扫描后有变化，已跳过");
        if (cancelled) parts.Add("操作已取消");
        else if (failed > 0) parts.Add($"{failed:N0} 项未能移走");
        return string.Join("；", parts);
    }

    /// <summary>网络位置和可移动磁盘通常没有回收站，确认时要提醒。</summary>
    public static bool MayLackRecycleBin(string root)
    {
        if (root.StartsWith(@"\\", StringComparison.Ordinal)) return true;
        try
        {
            var drive = Path.GetPathRoot(root);
            return !string.IsNullOrEmpty(drive)
                && new DriveInfo(drive).DriveType is DriveType.Network or DriveType.Removable;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
