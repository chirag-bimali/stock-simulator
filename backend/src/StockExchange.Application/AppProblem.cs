namespace StockExchange.Application;

/// <summary>A mistake the user can fix, for example wrong password or not enough cash.</summary>
public class AppProblem : Exception
{
    public int StatusCode { get; }

    public AppProblem(string message, int statusCode = 400) : base(message)
    {
        StatusCode = statusCode;
    }
}

/// <summary>Small helpers for turning user input into safe values.</summary>
public static class Input
{
    // PostgreSQL numeric(18,4): fourteen whole digits and four fractional digits.
    public const decimal MaxMoney = 99_999_999_999_999.9999m;

    /// <summary>Trims text and makes sure it is not empty.</summary>
    public static string RequiredText(string? value, string fieldName)
    {
        var text = (value ?? "").Trim();
        if (text.Length == 0)
            throw new AppProblem($"{fieldName} is required.");
        return text;
    }

    /// <summary>Accepts positive monetary inputs in whole paisa, without rounding away value.</summary>
    public static decimal PositiveAmount(decimal value, string fieldName)
    {
        if (value <= 0)
            throw new AppProblem($"{fieldName} must be greater than zero.");
        if (value > MaxMoney)
            throw new AppProblem($"{fieldName} exceeds the maximum of 99,999,999,999,999.99.");
        if (value != decimal.Round(value, 2))
            throw new AppProblem($"{fieldName} must have at most two decimal places.");
        return value;
    }

    public static long PositiveWholeNumber(long value, string fieldName)
    {
        if (value <= 0)
            throw new AppProblem($"{fieldName} must be at least 1.");
        return value;
    }
}
