namespace Monetail.Domain.Masters;

/// <summary>同名範囲の全保存行（期間外を含む）を呼び出し側から受け取る。</summary>
public static class MasterName
{
    public static bool IsInUse(string normalizedName, Guid? editedId, IEnumerable<(Guid Id, string Name)> savedNames) =>
        savedNames.Any(row => row.Id != editedId && string.Equals(row.Name, normalizedName, StringComparison.Ordinal));
}
