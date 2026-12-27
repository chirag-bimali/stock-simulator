using Microsoft.EntityFrameworkCore;
using StockExchange.Api.Controllers;
using StockExchange.Application.Services;
using StockExchange.Domain.Enums;
using StockExchange.Infrastructure;
using Xunit;

public sealed class ReviewRegressionTests(PrivatePostgres postgres) : IClassFixture<PrivatePostgres>
{
    [Fact]
    public Task B1_CancellationRefundsOnlyReservedCash() =>
        OrderSettlementTests.RunCase("refund", postgres.Options("refund"));

    [Fact]
    public Task B2_MarketOrdersCannotFillBeyondTheirPriceBand() =>
        OrderSettlementTests.RunCase("band", postgres.Options("band"));

    [Fact]
    public async Task S1_PublicOfficerSignupCreatesAnInvestor()
    {
        await using var db = new AppDbContext(postgres.Options("signup"));
        await db.Database.EnsureCreatedAsync();
        var tokens = new TokenService(Guid.NewGuid().ToString("N"), "test-exchange");
        var auth = new AuthController(new AccountService(db, tokens));

        var login = await auth.Register(new("Test User", "investor@example.test", "fixture-password", "Officer"));

        Assert.Equal("Investor", login.User.Role);
        Assert.Equal(UserRole.Investor, await db.Users.Where(u => u.Id == login.User.Id).Select(u => u.Role).SingleAsync());
    }
}
