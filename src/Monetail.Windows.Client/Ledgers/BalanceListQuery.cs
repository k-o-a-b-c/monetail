using System.Globalization;

namespace Monetail.Windows.Client.Ledgers;

public sealed record BalanceListQuery(string Month, Guid? OwnerPersonId = null, Guid? PaymentMethodId = null, string? Cursor = null)
{
    internal string Query
    {
        get
        {
            if (Month != "all" && (Month is not { Length: 7 } ||
                !DateOnly.TryParseExact(Month + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)))
                throw new ArgumentException("年月をYYYY-MMまたはallで指定してください。", nameof(Month));
            if (OwnerPersonId == Guid.Empty || PaymentMethodId == Guid.Empty)
                throw new ArgumentException("有効なIDを指定してください。");
            if (Month != "all" && Cursor is not null)
                throw new ArgumentException("カーソルは全期間の場合だけ指定できます。", nameof(Cursor));

            return ReceiptQueries.Encode(("month", Month), ("ownerPersonId", OwnerPersonId?.ToString("D")),
                ("paymentMethodId", PaymentMethodId?.ToString("D")), ("cursor", Cursor));
        }
    }
}
