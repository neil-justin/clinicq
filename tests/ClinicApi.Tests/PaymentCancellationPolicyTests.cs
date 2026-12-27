using ClinicApi.Domain;
using ClinicApi.Payments;

namespace ClinicApi.Tests;

public class PaymentCancellationPolicyTests
{
    [Fact]
    public void Covers_OnlyCancellationsBeforeTheStartTime()
    {
        var now = new DateTime(2026, 12, 27, 12, 0, 0, DateTimeKind.Utc);

        Assert.True(PaymentCancellationPolicy.Covers(now.AddMinutes(1), now));
        Assert.False(PaymentCancellationPolicy.Covers(now, now));
        Assert.False(PaymentCancellationPolicy.Covers(now.AddMinutes(-1), now));
    }

    [Fact]
    public void RefundableCentavos_ReturnsTheRemainingPaidBalance()
    {
        var paid = new Payment
        {
            Status = PaymentStatus.Paid,
            AmountCentavos = 50000,
            RefundedCentavos = 0,
        };
        var partial = new Payment
        {
            Status = PaymentStatus.PartiallyRefunded,
            AmountCentavos = 50000,
            RefundedCentavos = 10000,
        };
        var pending = new Payment { Status = PaymentStatus.Pending, AmountCentavos = 50000 };
        var refunded = new Payment
        {
            Status = PaymentStatus.Refunded,
            AmountCentavos = 50000,
            RefundedCentavos = 50000,
        };

        Assert.Equal(50000, PaymentCancellationPolicy.RefundableCentavos(paid));
        Assert.Equal(40000, PaymentCancellationPolicy.RefundableCentavos(partial));
        Assert.Equal(0, PaymentCancellationPolicy.RefundableCentavos(pending));
        Assert.Equal(0, PaymentCancellationPolicy.RefundableCentavos(refunded));
    }
}
