namespace FinCore.Domain;

/// <summary>
/// An amount in a currency's minor unit (piastres, cents) together with its ISO code.
/// Integers only: a ledger that adds 0.1 + 0.2 in binary floating point is a ledger that
/// quietly loses money. Every arithmetic result carries the currency it was computed in, and
/// mixing two currencies is a bug that throws rather than a bug that adds.
/// </summary>
public readonly record struct Money : IComparable<Money>
{
    private Money(long minor, string currency)
    {
        Minor = minor;
        Currency = currency;
    }

    public long Minor { get; }

    public string Currency { get; }

    public bool IsPositive => Minor > 0;

    public bool IsZero => Minor == 0;

    public static Money Of(long minor, string currency) => new(minor, Normalise(currency));

    public static Money Zero(string currency) => new(0, Normalise(currency));

    public static Money operator +(Money left, Money right) =>
        new(Checked(left, right).Minor + right.Minor, left.Currency);

    public static Money operator -(Money left, Money right) =>
        new(Checked(left, right).Minor - right.Minor, left.Currency);

    public static Money operator *(Money money, int factor) => new(money.Minor * factor, money.Currency);

    public Money Negate() => new(-Minor, Currency);

    public int CompareTo(Money other)
    {
        Checked(this, other);
        return Minor.CompareTo(other.Minor);
    }

    /// <summary>Display form with two decimals. The API never sends this; it sends minor units.</summary>
    public override string ToString() =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{Minor / 100m:0.00} {Currency}");

    /// <summary>Uppercase ISO-4217 shape: exactly three letters.</summary>
    public static string Normalise(string currency)
    {
        if (string.IsNullOrWhiteSpace(currency))
        {
            throw new DomainValidationException("A currency code is required.");
        }

        string normalised = currency.Trim().ToUpperInvariant();
        if (normalised.Length != 3 || !normalised.All(char.IsAsciiLetterUpper))
        {
            throw new DomainValidationException($"'{currency}' is not a three-letter ISO-4217 currency code.");
        }

        return normalised;
    }

    private static Money Checked(Money left, Money right) =>
        string.Equals(left.Currency, right.Currency, StringComparison.Ordinal)
            ? left
            : throw new CurrencyMismatchException(left.Currency, right.Currency);
}
