using System.IO;

namespace FileTabs;

/// <summary>
/// 双栏互拷的纯判定：已经在目标目录里的源项要剔除，否则复制会生成
/// "副本"，移动则是空操作。抽出来脱离窗口单测。
/// </summary>
public static class PaneTransferLogic
{
    public static List<string> SourcesOutside(string destination, IEnumerable<string> sources)
    {
        var result = new List<string>();
        foreach (var source in sources)
        {
            var parent = Path.GetDirectoryName(source);
            if (parent is null || !ShellFileOperations.IsSamePath(parent, destination))
            {
                result.Add(source);
            }
        }
        return result;
    }
}
