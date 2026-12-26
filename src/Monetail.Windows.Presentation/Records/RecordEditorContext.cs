using Monetail.Windows.Client.Transfers;
using Monetail.Windows.Client.Transport;

namespace Monetail.Windows.Presentation.Records;

// 入力値を持たず、入力画面が利用する既存Clientと認証コンテキストだけを束ねる。
public sealed class RecordEditorContext(MonetailApiClient api,
    Guid ledgerId, Guid accountId, string origin, CancellationToken windowToken, TransferRevisionConflicts? transferConflicts = null)
{
    public MonetailApiClient Api { get; private set; } = api;
    public Guid LedgerId { get; } = ledgerId;
    public Guid AccountId { get; } = accountId;
    public string Origin { get; } = origin;
    internal TransferRevisionConflicts TransferConflicts { get; } = transferConflicts ?? new();
    // 書込にPageの読取取消を流用しない。
    public CancellationToken WindowToken { get; } = windowToken;
    public void Rebind(MonetailApiClient currentApi) => Api = currentApi;
}
