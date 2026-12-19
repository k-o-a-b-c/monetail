namespace Monetail.Domain.Receipts;

public static class ReceiptGroupCategory
{
    public static bool CanKeepGroupId(Guid storedCategoryId, Guid requestedCategoryId) =>
        storedCategoryId == requestedCategoryId;
}
