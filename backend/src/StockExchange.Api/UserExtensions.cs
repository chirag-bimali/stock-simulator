using System.Security.Claims;

namespace StockExchange.Api;

/// <summary>Little helpers the controllers use to read the logged-in user and their role.</summary>
public static class UserExtensions
{
    public static int GetUserId(this ClaimsPrincipal user)
    {
        var id = user.FindFirstValue(ClaimTypes.NameIdentifier);
        return int.Parse(id ?? "0");
    }

    public static string GetRole(this ClaimsPrincipal user) =>
        user.FindFirstValue(ClaimTypes.Role) ?? "";

    public static bool IsAdmin(this ClaimsPrincipal user) => user.GetRole() == "Admin";
    public static bool CanManageIpos(this ClaimsPrincipal user) =>
        user.GetRole() == "Admin" || user.GetRole() == "Officer";
    public static bool IsCompany(this ClaimsPrincipal user) =>
        user.GetRole() == "Company" || user.GetRole() == "Admin";
}
