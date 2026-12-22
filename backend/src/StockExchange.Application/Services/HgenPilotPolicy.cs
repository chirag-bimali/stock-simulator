using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using StockExchange.Domain;
using StockExchange.Domain.Entities;

namespace StockExchange.Application.Services;

/// <summary>
/// Protection rules for the imported HGEN pilot history. Imported pilot accounts are
/// identified by the reserved email suffix, stay read-only, and are hidden from live
/// social/admin views while their mixed fills remain real market activity.
/// </summary>
public static class HgenPilotPolicy
{
    public const string ReservedEmailSuffix = "@hgen.pilot.invalid";
    public const string ReservedEmailLikePattern = "%" + ReservedEmailSuffix;
    public const string PilotCompanyEmail = "hgen.company@pilot.invalid";
    public const string PilotOfficerEmail = "hgen.officer@pilot.invalid";
    public const string HgenSymbol = "HGEN";

    public static string NormalizeEmail(string? email) =>
        (email ?? "").Trim().ToLowerInvariant();

    public static bool IsReservedEmail(string? email)
    {
        var normalized = NormalizeEmail(email);
        return normalized == PilotCompanyEmail ||
               normalized == PilotOfficerEmail ||
               normalized.EndsWith(ReservedEmailSuffix, StringComparison.Ordinal);
    }

    public static bool IsReservedUser(User user) => IsReservedEmail(user.Email);

    public static bool IsHgenSymbol(string? symbol) =>
        string.Equals(symbol?.Trim(), HgenSymbol, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The isolated v3/v4 pilot runners register mock accounts inside BusinessClock with both
    /// opt-outs disabled. Public signup never enters this scope and reserved logins stay denied.
    /// </summary>
    public static bool IsPilotRegistrationScope =>
        !BusinessClock.SignupBonusEnabled && !BusinessClock.BotHoldingsEnabled;

    /// <summary>EF Core/SQL predicate for every reserved pilot account form.</summary>
    public static readonly Expression<Func<User, bool>> IsReservedUserQuery = u =>
        EF.Functions.Like(u.Email.ToLower(), ReservedEmailLikePattern) ||
        u.Email.ToLower() == PilotCompanyEmail ||
        u.Email.ToLower() == PilotOfficerEmail;

    public static IQueryable<User> ReservedUsers(this IQueryable<User> users) =>
        users.Where(IsReservedUserQuery);

    /// <summary>
    /// SQL-side exact suffix filter for pilot accounts. Apply before any paging limit so
    /// imported history cannot push real rows out of admin lists.
    /// </summary>
    public static IQueryable<User> ExcludeReservedUsers(this IQueryable<User> users) =>
        users.Where(u => !(
            EF.Functions.Like(u.Email.ToLower(), ReservedEmailLikePattern) ||
            u.Email.ToLower() == PilotCompanyEmail ||
            u.Email.ToLower() == PilotOfficerEmail));
}
