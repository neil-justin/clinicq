using ClinicApi.Domain;

namespace ClinicApi.Tests;

public class PaymentStateMachineTests
{
    [Theory]
    [InlineData(PaymentStatus.Pending, PaymentStatus.Paid)]
    [InlineData(PaymentStatus.Pending, PaymentStatus.Failed)]
    [InlineData(PaymentStatus.Pending, PaymentStatus.Expired)]
    [InlineData(PaymentStatus.Paid, PaymentStatus.PartiallyRefunded)]
    [InlineData(PaymentStatus.Paid, PaymentStatus.Refunded)]
    [InlineData(PaymentStatus.PartiallyRefunded, PaymentStatus.PartiallyRefunded)]
    [InlineData(PaymentStatus.PartiallyRefunded, PaymentStatus.Refunded)]
    public void AllowsLegalTransitions(string from, string to)
    {
        Assert.True(PaymentStateMachine.CanTransition(from, to));
        Assert.Equal(to, PaymentStateMachine.Transition(from, to));
    }

    [Theory]
    [InlineData(PaymentStatus.Pending, PaymentStatus.Refunded)]
    [InlineData(PaymentStatus.Paid, PaymentStatus.Pending)]
    [InlineData(PaymentStatus.Refunded, PaymentStatus.Paid)]
    [InlineData(PaymentStatus.Failed, PaymentStatus.Paid)]
    [InlineData(PaymentStatus.Expired, PaymentStatus.Paid)]
    public void RejectsIllegalTransitions(string from, string to)
    {
        Assert.False(PaymentStateMachine.CanTransition(from, to));
        Assert.Throws<InvalidOperationException>(() => PaymentStateMachine.Transition(from, to));
    }

    [Fact]
    public void AfterRefund_ReturnsPartialUntilTheWholeDepositIsReturned()
    {
        Assert.Equal(PaymentStatus.PartiallyRefunded, PaymentStateMachine.AfterRefund(50000, 10000));
        Assert.Equal(PaymentStatus.Refunded, PaymentStateMachine.AfterRefund(50000, 50000));
    }

    [Theory]
    [InlineData(50000, 0)]
    [InlineData(50000, 50001)]
    [InlineData(0, 1)]
    public void AfterRefund_RejectsOutOfRangeTotals(long amount, long refunded)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PaymentStateMachine.AfterRefund(amount, refunded));
    }
}
