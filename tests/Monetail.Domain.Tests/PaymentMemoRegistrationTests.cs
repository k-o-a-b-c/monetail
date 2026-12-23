using Monetail.Domain.PaymentMemos;
using Monetail.Domain.Text;
using Xunit;

namespace Monetail.Domain.Tests;

public sealed class PaymentMemoRegistrationTests
{
    [Fact]
    public void EitherACheckDateOrAMemoIsEnoughToSave()
    {
        Assert.Equal(PaymentMemoAction.Save, PaymentMemoRegistration.Decide(null, DateOnly.MaxValue, null));
        Assert.Equal(PaymentMemoAction.Save, PaymentMemoRegistration.Decide(null, null, "確認"));
        Assert.Equal(PaymentMemoAction.Save, PaymentMemoRegistration.Decide((null, "確認"), DateOnly.MaxValue, "確認"));
    }

    [Fact]
    public void ClearingBothValuesDeletesOnlyAnExistingRow()
    {
        Assert.True(SavedText.TryNormalize(" \r\n　", required: false, out var empty));
        Assert.Equal(PaymentMemoAction.Delete, PaymentMemoRegistration.Decide((null, "確認"), null, empty));
        Assert.Equal(PaymentMemoAction.NoChange, PaymentMemoRegistration.Decide(null, null, empty));
    }

    [Fact]
    public void UnchangedMeansEqualToTheStoredValuesWithoutRenormalizingThem()
    {
        var day = new DateOnly(2026, 12, 31);
        Assert.True(SavedText.TryNormalize(" 確\n認 ", required: false, out var memo));
        Assert.Equal(PaymentMemoAction.NoChange, PaymentMemoRegistration.Decide((day, "確認"), day, memo));
        Assert.Equal(PaymentMemoAction.Save, PaymentMemoRegistration.Decide((day, " 確認 "), day, memo));
        Assert.Equal(PaymentMemoAction.Save, PaymentMemoRegistration.Decide((day, ""), day, null));
    }
}
