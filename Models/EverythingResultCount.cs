namespace FileTabs;

/// <summary>
/// Everything 结果计数文案。命中数达到上限时必须标明截断，避免用户把
/// 前 100 条当成全部结果。
/// </summary>
public static class EverythingResultCount
{
    public const int DefaultLimit = 100;

    public static string Format(int shown, uint? totalHits = null, int limit = DefaultLimit)
    {
        if (shown < limit)
        {
            return $"{shown} 个结果";
        }

        if (totalHits is { } total && total > (uint)shown)
        {
            return $"共 {total} 项，显示前 {shown} 项。";
        }

        if (totalHits is { } exact && exact == (uint)shown)
        {
            return $"{shown} 个结果";
        }

        return $"显示前 {shown} 项，可能还有更多结果。";
    }
}
