namespace StockExchange.Application;

/// <summary>Can create and read login tokens, and tell who is asking.</summary>
public interface ITokenService
{
    string CreateToken(int userId, string email, string role);
}

/// <summary>The person who made the current request.</summary>
public record CurrentUser(int UserId, string Email, string Role);
