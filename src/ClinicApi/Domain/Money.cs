using System.Globalization;

namespace ClinicApi.Domain;

/// <summary>An amount in a supported currency, stored as integer centavos so arithmetic stays exact.</summary>
public readonly record struct Money
{
    public const string Php = "PHP";

    private Money(long centavos, string currency)
    {
        Centavos = centavos;
        Currency = currency;
    }

    public long Centavos { get; }

    public string Currency { get; }

    public static Money FromCentavos(long centavos, string currency = Php)
    {
        if (centavos < 0)
            throw new ArgumentOutOfRangeException(nameof(centavos), "Money cannot be negative.");
        if (!string.Equals(currency, Php, StringComparison.Ordinal))
            throw new ArgumentException("Only PHP is supported.", nameof(currency));

        return new Money(centavos, currency);
    }

    public Money Add(Money other)
    {
        EnsureSameCurrency(other);
        return FromCentavos(checked(Centavos + other.Centavos), Currency);
    }

    public Money Subtract(Money other)
    {
        EnsureSameCurrency(other);
        if (other.Centavos > Centavos)
            throw new ArgumentOutOfRangeException(nameof(other), "Cannot subtract more than the amount.");
        return FromCentavos(Centavos - other.Centavos, Currency);
    }

    public override string ToString() =>
        $"{Currency} {(Centavos / 100m).ToString("0.00", CultureInfo.InvariantCulture)}";

    private void EnsureSameCurrency(Money other)
    {
        if (!string.Equals(Currency, other.Currency, StringComparison.Ordinal))
            throw new ArgumentException("Currencies must match.", nameof(other));
    }
}
