namespace Monetail.Api.Features.Monetail.Ledgers;

/// <summary>家計簿の人物一人に所有される支払方法。所有者は作成後変更しない。</summary>
public sealed class LedgerPaymentMethod
{
    public Guid LedgerId { get; set; }
    public Guid Id { get; set; }
    public Guid OwnerPersonId { get; init; }
    public string Name { get; set; } = null!;
    public int DisplayOrder { get; set; }
    public DateOnly? ValidFrom { get; set; }
    public DateOnly? ValidTo { get; set; }
    public bool HasValuation { get; set; }
    public Guid Revision { get; set; }
}
