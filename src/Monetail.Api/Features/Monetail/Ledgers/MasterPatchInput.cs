namespace Monetail.Api.Features.Monetail.Ledgers;

/// <summary>人物・科目・支払方法の部分更新で共通の形式を読み、日付の省略と明示nullを区別する。</summary>
internal sealed class MasterPatchInput(LedgerPayload input)
{
    internal Guid Revision { get; } = input.Uuid("revision");
    internal string? Name { get; } = input.Has("name") ? input.Text("name") : null;
    internal bool HasValidFrom { get; } = input.Has("validFrom");
    internal bool HasValidTo { get; } = input.Has("validTo");
    internal DateOnly? ValidFrom { get; } = input.Date("validFrom");
    internal DateOnly? ValidTo { get; } = input.Date("validTo");

    internal (DateOnly? From, DateOnly? To) MergePeriod(DateOnly? currentFrom, DateOnly? currentTo) =>
        (HasValidFrom ? ValidFrom : currentFrom, HasValidTo ? ValidTo : currentTo);
}
