using ClinicApi.Domain;

namespace ClinicApi.Tests;

public class MoneyTests
{
    [Fact]
    public void FromCentavos_KeepsPhpIntegerAmount()
    {
        var money = Money.FromCentavos(50000);

        Assert.Equal(50000, money.Centavos);
        Assert.Equal("PHP", money.Currency);
        Assert.Equal("PHP 500.00", money.ToString());
    }

    [Fact]
    public void FromCentavos_RejectsNegativeAmount()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Money.FromCentavos(-1));
    }

    [Fact]
    public void FromCentavos_RejectsUnsupportedCurrency()
    {
        Assert.Throws<ArgumentException>(() => Money.FromCentavos(100, "USD"));
    }

    [Fact]
    public void AddAndSubtract_StayExactInCentavos()
    {
        var deposit = Money.FromCentavos(50000);
        var partial = Money.FromCentavos(10000);

        Assert.Equal(40000, deposit.Subtract(partial).Centavos);
        Assert.Equal(60000, deposit.Add(partial).Centavos);
    }

    [Fact]
    public void Subtract_RejectsAmountLargerThanBalance()
    {
        var deposit = Money.FromCentavos(50000);
        var larger = Money.FromCentavos(50001);

        Assert.Throws<ArgumentOutOfRangeException>(() => deposit.Subtract(larger));
    }
}
