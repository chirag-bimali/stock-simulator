using Microsoft.EntityFrameworkCore;
using StockExchange.Application.Contracts;
using StockExchange.Domain;
using StockExchange.Domain.Entities;
using StockExchange.Domain.Enums;

namespace StockExchange.Application.Services;

/// <summary>Sign up, log in, and look up the current user.</summary>
public class AccountService
{
    public const decimal SignupBonus = 100_000m;   // every new user starts with this much virtual cash

    private readonly IAppDatabase _db;
    private readonly ITokenService _tokens;

    public AccountService(IAppDatabase db, ITokenService tokens)
    {
        _db = db;
        _tokens = tokens;
    }

    public async Task<LoginResult> RegisterAsync(RegisterRequest request)
    {
        var fullName = Input.RequiredText(request.FullName, "Full name");
        var email = Input.RequiredText(request.Email, "Email").ToLowerInvariant();
        if (HgenPilotPolicy.IsReservedEmail(email) && !HgenPilotPolicy.IsPilotRegistrationScope)
            throw new AppProblem("This email address is reserved for HGEN pilot history.");
        var password = Input.RequiredText(request.Password, "Password");
        if (password.Length < 6)
            throw new AppProblem("Password must be at least 6 characters long.");

        if (await _db.Users.AnyAsync(u => u.Email == email))
            throw new AppProblem("An account with this email already exists.");

        // Anyone can sign up as an investor or an officer. The admin is created at startup only.
        var role = ParsePublicRole(request.Role);

        var signupBonus = BusinessClock.SignupBonusEnabled ? SignupBonus : 0m;
        var passwordHash = BusinessClock.PasswordWorkFactor is int workFactor
            ? BCrypt.Net.BCrypt.HashPassword(password, workFactor)
            : BCrypt.Net.BCrypt.HashPassword(password);
        var user = new User
        {
            FullName = fullName,
            Email = email,
            PasswordHash = passwordHash,
            Role = role,
            WalletBalance = signupBonus,
            JoinedAt = BusinessClock.UtcNow
        };
        _db.Users.Add(user);
        await _db.SaveChangesAsync();

        if (signupBonus > 0)
        {
            AddWelcomeLedgerEntry(user);
            await _db.SaveChangesAsync();
        }

        return BuildLoginResult(user);
    }

    public async Task<LoginResult> LoginAsync(LoginRequest request)
    {
        var email = (request.Email ?? "").Trim().ToLowerInvariant();
        // Imported pilot accounts never log in; reject before any password hash work.
        if (HgenPilotPolicy.IsReservedEmail(email))
            throw new AppProblem("Email or password is incorrect.", 401);

        var user = await _db.Users.FirstOrDefaultAsync(u => u.Email == email);
        if (user == null || !BCrypt.Net.BCrypt.Verify(request.Password ?? "", user.PasswordHash))
            throw new AppProblem("Email or password is incorrect.", 401);

        return BuildLoginResult(user);
    }

    public async Task<UserView> GetUserAsync(int userId)
    {
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId)
                   ?? throw new AppProblem("User not found.", 404);
        return ToView(user);
    }

    public UserView ToView(User user) =>
        new(user.Id, user.FullName, user.Email, user.Role.ToString(), user.WalletBalance, user.JoinedAt, user.IsBot);

    private LoginResult BuildLoginResult(User user) =>
        new(_tokens.CreateToken(user.Id, user.Email, user.Role.ToString()), ToView(user));

    private static UserRole ParsePublicRole(string? roleText)
    {
        // "Admin" is never handed out by the public signup form.
        if (string.Equals(roleText, "Officer", StringComparison.OrdinalIgnoreCase))
            return UserRole.Officer;
        if (string.Equals(roleText, "Company", StringComparison.OrdinalIgnoreCase))
            return UserRole.Company;
        return UserRole.Investor;
    }

    private void AddWelcomeLedgerEntry(User user)
    {
        _db.LedgerEntries.Add(new LedgerEntry
        {
            UserId = user.Id,
            Type = "WelcomeBonus",
            Description = "Starting virtual cash",
            Amount = SignupBonus,
            BalanceAfter = SignupBonus,
            ReferenceId = $"WELCOME-{user.Id:0000}",
            HappenedAt = user.JoinedAt
        });
    }
}
