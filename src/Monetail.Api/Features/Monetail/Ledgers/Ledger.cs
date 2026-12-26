using Monetail.Domain.Ledgers;
namespace Monetail.Api.Features.Monetail.Ledgers;

/// <summary>家計簿の名前・作成者・更新版を保存する。</summary>
public sealed class Ledger
{
    /// <summary>家計簿名の最大文字数を定める。</summary>
    public const int NameMaxLength = 100;
    /// <summary>家計簿の識別子を保持する。</summary>
    public Guid Id { get; set; }
    /// <summary>前後の空白を除いた家計簿名を保持する。</summary>
    public string Name { get; set; } = null!;
    /// <summary>作成したアカウントの識別子を保持する。</summary>
    public string CreatedByAuthUserId { get; set; } = null!;
    /// <summary>作成日時をUTCで保持する。</summary>
    public DateTime CreatedAtUtc { get; set; }
    /// <summary>家計簿の更新版を保持する。</summary>
    public Guid Revision { get; set; }
    /// <summary>人物の構成と共通順の更新版を保持する。</summary>
    public Guid PeopleOrderRevision { get; set; } = Guid.NewGuid();
    /// <summary>科目の構成と共通順の更新版。家計簿名・人物順とは独立して照合する。</summary>
    public Guid CategoryOrderRevision { get; set; } = Guid.NewGuid();
}

/// <summary>家計簿への参加と家計簿内の役割を保存する。</summary>
public sealed class LedgerMember
{
    /// <summary>参加する家計簿の識別子を保持する。</summary>
    public Guid LedgerId { get; set; }
    /// <summary>参加するアカウントの識別子を保持する。</summary>
    public string AuthUserId { get; set; } = null!;
    /// <summary>アカウントの家計簿一覧における順位値を保持する。</summary>
    public int DisplayOrder { get; set; }
    /// <summary>Viewer・Editor・Adminの役割を保持する。</summary>
    public LedgerRole Role { get; set; }
    /// <summary>参加日時をUTCで保持する。</summary>
    public DateTime JoinedAtUtc { get; set; }
    /// <summary>参加状態の更新版を保持する。</summary>
    public Guid Revision { get; set; }
    /// <summary>同じ家計簿の人物との任意の対応を保持する。</summary>
    public Guid? PersonId { get; set; }
}
