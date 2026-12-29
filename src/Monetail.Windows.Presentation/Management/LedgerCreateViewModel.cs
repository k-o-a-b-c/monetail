using System.Net;
using System.Text.Json;
using Monetail.Domain.Text;
using Monetail.Windows.Authentication;
using Monetail.Windows.Client.Ledgers;
using Monetail.Windows.Client.Transport;

namespace Monetail.Windows.Presentation.Management;

/// <summary>家計簿の追加一回に限る入力、初回・再送と終端の状態。所属一覧自体は保持しない。</summary>
public sealed class LedgerCreateViewModel
{
    private enum Phase { Editing, Unknown, Rejected, MembershipPending, Ended }

    private Phase phase;
    private int? rejectedNameBytes;
    private string name = "";
    private const string MembershipNotice =
        "作成結果を確認できませんでした。現在の参加を確認できないため、再試行を終了しました。";

    public string Name
    {
        get => name;
        set
        {
            if (!IsReadOnly)
                name = value;
        }
    }

    public LedgerCreationDraft? Draft { get; private set; }
    public string? Notice { get; private set; }
    public bool IsReadOnly => phase != Phase.Editing;
    public bool IsRejected => phase == Phase.Rejected;
    public bool NeedsMembership => phase == Phase.MembershipPending;
    public bool CanSubmit => phase == Phase.Unknown && rejectedNameBytes is null ||
        phase == Phase.Editing && (rejectedNameBytes is not int size ||
            SavedText.TryNormalize(Name, required: true, out var normalized) && NameBytes(normalized!) < size);
    public string PrimaryLabel => phase == Phase.Unknown ? "再試行" : phase == Phase.Editing ? "作成" : "";
    public string CloseLabel => phase == Phase.Unknown ? "結果未確認のまま閉じる" : phase == Phase.Editing ? "キャンセル" : "閉じる";

    private static int NameBytes(string value) => JsonEncodedText.Encode(value).EncodedUtf8Bytes.Length;

    public void ShowFailure(string message) => Notice = NeedsMembership ? MembershipNotice + " " + message : message;

    public void MembershipRead()
    {
        if (NeedsMembership)
            phase = Phase.Ended;
        Notice = MembershipNotice;
    }

    public void Resume()
    {
        if (NeedsMembership)
            ShowFailure("参加中の家計簿一覧の取得を再試行してください。");
        else if (phase == Phase.Editing)
            Notice = "再ログインしました。作成するには入力を確認してください。";
    }

    // 入力エラーは通信操作（一覧の通知を閉じる・共通busy）に入る前に欄へ返す。
    public void PrepareSubmission()
    {
        if (phase != Phase.Editing || !CanSubmit)
            return;
        var normalized = LedgerCreationDraft.ValidateName(Name);
        if (Draft?.Name != normalized)
            Draft = new LedgerCreationDraft(normalized);
    }

    public async Task<LedgerList?> SubmitPreparedAsync(MonetailApiClient api, CancellationToken token)
    {
        if (!CanSubmit || Draft is not { } draft)
            return null;
        var replay = phase == Phase.Unknown;
        try
        {
            var saved = await api.CreateLedgerAsync(draft, replay: replay, token: token);
            Draft = null;
            phase = Phase.Ended;
            return saved;
        }
        catch (LedgerRequestException error)
        {
            switch (error.StatusCode)
            {
                case HttpStatusCode.UnprocessableEntity:
                    Draft = null;
                    phase = Phase.Rejected;
                    Notice = replay ? "作成結果を確認できませんでした。この要求の再試行を終了しました。" :
                        "作成要求の内容が一致しません。この要求は終了しました。新しい作成操作を開始してください。";
                    break;
                case HttpStatusCode.RequestEntityTooLarge:
                case HttpStatusCode.UnsupportedMediaType:
                    if (!replay)
                        Draft = null;
                    if (error.StatusCode == HttpStatusCode.RequestEntityTooLarge)
                        rejectedNameBytes = NameBytes(draft.Name);
                    var reason = error.StatusCode == HttpStatusCode.UnsupportedMediaType ? "通信形式に問題があります。" :
                        replay ? "送信データ量が上限を超えています。" : "送信データ量が上限を超えています。名前を短くしてください。";
                    Notice = replay ? reason + " 作成結果は未確認です。元の要求を保持しています。" : reason;
                    break;
                case HttpStatusCode.NotFound when replay:
                    Draft = null;
                    phase = Phase.MembershipPending;
                    Notice = MembershipNotice;
                    break;
                default:
                    if (!replay)
                    {
                        Draft = null;
                        throw;
                    }
                    Notice = error.StatusCode == HttpStatusCode.ServiceUnavailable
                        ? "サーバーが一時的に利用できません。 作成結果は未確認です。元の要求を保持しています。"
                        : "再試行は拒否されました。作成結果は未確認です。元の要求を保持しています。";
                    break;
            }
        }
        catch (Exception error) when (error is ApiConnectionException or AuthenticationContextChangedException or OperationCanceledException)
        {
            phase = Phase.Unknown;
            rejectedNameBytes = null;
            Notice = "作成結果を確認できませんでした。同じ要求で再試行してください。";
            if (error is AuthenticationContextChangedException)
                throw;
        }
        return null;
    }
}
