using Microsoft.EntityFrameworkCore;
using StockExchange.Application.Services;
using StockExchange.Domain.Entities;
using StockExchange.Domain.Enums;
using StockExchange.Infrastructure;

if (args.Length != 1 || !Path.IsPathFullyQualified(args[0]) || !Directory.Exists(args[0]))
    throw new ArgumentException("Use run.sh to create a disposable PostgreSQL cluster.");

var connection = new Npgsql.NpgsqlConnectionStringBuilder
{
    Host = args[0], Database = "postgres", Username = "expansion_test", Pooling = false
}.ConnectionString;
var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connection).Options;
await using var db = new AppDbContext(options);
await db.Database.EnsureCreatedAsync();

var company = new User { FullName = "Fixture Company", Email = "company@fictional.invalid", Role = UserRole.Company };
var first = new User { FullName = "Applicant One", Email = "one@fictional.invalid", Role = UserRole.Investor };
var second = new User { FullName = "Applicant Two", Email = "two@fictional.invalid", Role = UserRole.Investor };
db.Users.AddRange(company, first, second);
var ipo = new Ipo
{
    CompanyUserId = 1,
    CompanyName = "Tiny Fictional Co",
    Symbol = "TINY",
    Sector = "Fixture",
    TotalShares = 1,
    PricePerShare = 10m,
    Status = IpoStatus.Open,
    ProposedOpenDate = DateTime.UtcNow.Date,
    OpenDate = DateTime.UtcNow.Date
};
db.Ipos.Add(ipo);
await db.SaveChangesAsync();
db.IpoApplications.AddRange(
    new IpoApplication { IpoId = ipo.Id, UserId = first.Id, SharesRequested = 1, AmountPaid = 10m },
    new IpoApplication { IpoId = ipo.Id, UserId = second.Id, SharesRequested = 1, AmountPaid = 10m });
await db.SaveChangesAsync();

var result = await new IpoService(db).AllotAsync(ipo.Id);
db.ChangeTracker.Clear();
var allotted = await db.IpoApplications.Where(a => a.IpoId == ipo.Id).SumAsync(a => a.SharesAllotted);
var refunded = await db.LedgerEntries.Where(e => e.Type == "IpoRefund").SumAsync(e => e.Amount);
if (allotted != 1 || result.SharesAllotted != 1 || refunded != 10m)
    throw new Exception($"Oversubscribed allotment must conserve one offered share and refund one application: allotted={allotted}, result={result.SharesAllotted}, refunded={refunded}");
if (await db.Stocks.CountAsync(s => s.Symbol == "TINY") != 1)
    throw new Exception("Allotment must list the stock exactly once.");
Console.WriteLine("PASS: oversubscribed IPO allocation conserves supply and refunds the unfilled application");
await IpoAllocationTests.RunAsync(options, company.Id);
await DepositIdempotencyTests.RunAsync(options);
await CrossBookWalletRaceTests.RunAsync(options);
await ExpansionPilotTests.RunAsync(options);
await CohortIsolationTests.RunAsync(options);
await ExpansionSchemaUpgradeTests.RunAsync(options);
