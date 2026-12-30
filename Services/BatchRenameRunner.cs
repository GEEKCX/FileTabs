using System.IO;
using System.Runtime.InteropServices;

namespace FileTabs;

internal sealed record RenameUndoResult(
    Dictionary<string, string> Restored,
    List<(RenameHistoryItem Item, string Reason)> Failures);

/// <summary>在后台 STA 线程上执行和撤销批量重命名，并维护撤销记录。</summary>
internal static class BatchRenameRunner
{
    /// <summary>返回与 items 一一对应的结果，null 表示成功。</summary>
    public static async Task<Exception?[]> RenameAsync(IReadOnlyList<RenamePreviewItem> items)
    {
        var outcomes = new Exception?[items.Count];
        await ShellFileOperations.RunOnStaThread(() =>
        {
            // 预览之后磁盘可能变了：目标被占用的项直接报错，不交给系统弹冲突框。
            var pending = new List<int>(items.Count);
            for (var i = 0; i < items.Count; i++)
            {
                var target = TargetOf(items[i]);
                if (!Path.Exists(items[i].SourcePath)) outcomes[i] = new FileNotFoundException("项目已不存在");
                else if (!string.Equals(target, items[i].SourcePath, StringComparison.OrdinalIgnoreCase)
                         && Path.Exists(target)) outcomes[i] = new IOException("目标名称已被占用");
                else pending.Add(i);
            }
            var results = Run(pending.Select(i => (items[i].SourcePath, items[i].NewName)).ToList());
            var history = new RenameHistory { At = DateTime.Now };
            for (var i = 0; i < pending.Count; i++)
            {
                var index = pending[i];
                outcomes[index] = results[i];
                if (results[i] is null)
                    history.Items.Add(new RenameHistoryItem { OldPath = items[index].SourcePath, NewPath = TargetOf(items[index]) });
            }
            if (history.Items.Count > 0) AppStorage.SaveRenameHistory(history);
        });
        return outcomes;
    }

    public static async Task<RenameUndoResult> UndoAsync(RenameHistory history)
    {
        var restored = new Dictionary<string, string>(StringComparer.Ordinal);
        var failures = new List<(RenameHistoryItem, string)>();
        await ShellFileOperations.RunOnStaThread(() =>
        {
            // 逆序撤销，保证多条互换/链式改名时每一步的目标都是空闲的。
            var steps = Enumerable.Reverse(history.Items).ToList();
            var batched = ShellFileOperations.AreIndependentRenames(steps.Select(Step).ToList());
            var pending = new List<RenameHistoryItem>();

            void Flush()
            {
                if (pending.Count == 0) return;
                var outcomes = Run(pending.Select(Step).ToList());
                for (var i = 0; i < pending.Count; i++)
                {
                    if (outcomes[i] is { } failure) failures.Add((pending[i], Describe(failure)));
                    else restored[pending[i].NewPath] = pending[i].OldPath;
                }
                pending.Clear();
            }

            foreach (var item in steps)
            {
                if (!Path.Exists(item.NewPath))
                {
                    failures.Add((item, "文件已不存在"));
                    continue;
                }
                // 只改大小写时 OldPath 指向的仍是同一个文件，不算占用。
                if (!string.Equals(item.OldPath, item.NewPath, StringComparison.OrdinalIgnoreCase)
                    && Path.Exists(item.OldPath))
                {
                    failures.Add((item, "原名称已被占用"));
                    continue;
                }
                pending.Add(item);
                // 有依赖时逐步执行，下一步的占用检查才能看到上一步的结果。
                if (!batched) Flush();
            }
            Flush();

            if (failures.Count == 0) AppStorage.ClearRenameHistory();
            else
            {
                // 恢复成原来的执行顺序，下次撤销仍按逆序进行。
                var failed = failures.Select(f => f.Item1).ToHashSet();
                AppStorage.SaveRenameHistory(new RenameHistory
                {
                    At = history.At,
                    Items = history.Items.Where(failed.Contains).ToList(),
                });
            }
        });
        return new RenameUndoResult(restored, failures);
    }

    public static string TargetOf(RenamePreviewItem item)
        => Path.Combine(Path.GetDirectoryName(item.SourcePath) ?? "", item.NewName);

    public static string Describe(Exception ex) => ex switch
    {
        OperationCanceledException => "已取消",
        UnauthorizedAccessException => "没有权限",
        FileNotFoundException => "项目已不存在",
        _ when string.IsNullOrWhiteSpace(ex.Message) => "未能完成重命名",
        _ => ex.Message.Trim(),
    };

    private static (string Source, string NewName) Step(RenameHistoryItem item)
        => (item.NewPath, Path.GetFileName(item.OldPath));

    private static Exception?[] Run(List<(string Source, string NewName)> renames)
    {
        try
        {
            return ShellFileOperations.RenameBatch(renames);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or COMException or OperationCanceledException or InvalidOperationException)
        {
            return Enumerable.Repeat<Exception?>(ex, renames.Count).ToArray();
        }
    }
}
