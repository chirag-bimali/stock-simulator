using Microsoft.EntityFrameworkCore;
using StockExchange.Application.Contracts;
using StockExchange.Application.Services;
using StockExchange.Domain.Entities;
using StockExchange.Domain.Enums;
using StockExchange.Infrastructure;

internal static class IpoAllocationTests
{
    internal static async Task RunAsync(DbContextOptions<AppDbContext> options, int companyId)
    {
        await CheckCase(options, companyId, "UNDER", 10, [2, 3], 5, 0m);
        await CheckCase(options, companyId, "EXACT", 5, [2, 3], 5, 0m);
        await CheckCase(options, companyId, "SMALL", 1, [1, 1, 1], 1, 20m, expectedZeroShares: 2);
        await CheckAppliedRefunds(options, companyId);
    }

    private static async Task CheckAppliedRefunds(DbContextOptions<AppDbContext> options, int companyId)
    {
        int ipoId;
        int[] applicantIds;
        await using (var seed = new AppDbContext(options))
        {
            var applicants = new[]
            {
                new User { FullName = "Paid Applicant One", Email = "paid-one@fictional.invalid", Role = UserRole.Investor },
                new User { FullName = "Paid Applicant Two", Email = "paid-two@fictional.invalid", Role = UserRole.Investor }
            };
            seed.Users.AddRange(applicants);
            seed.Ipos.Add(new Ipo
            {
                CompanyUserId = companyId,
                CompanyName = "Paid Refund Fixture",
                Symbol = "PAID",
                Sector = "Fixture",
                TotalShares = 1,
                PricePerShare = 10m,
                Status = IpoStatus.Open,
                ProposedOpenDate = DateTime.UtcNow.Date,
                OpenDate = DateTime.UtcNow.Date
            });
            await seed.SaveChangesAsync();
            ipoId = seed.Ipos.Local.Single(ipo => ipo.Symbol == "PAID").Id;
            applicantIds = applicants.Select(user => user.Id).ToArray();
        }

        foreach (var userId in applicantIds)
        {
            await using var fundDb = new AppDbContext(options);
            await new WalletService(fundDb).DepositAsync(userId,
                new DepositRequest(20m, "BankTransfer", null, $"PAID-FUND-{userId}"));
        }
        foreach (var userId in applicantIds)
        {
            await using var applyDb = new AppDbContext(options);
            await new IpoService(applyDb).ApplyAsync(userId, new ApplyIpoRequest(ipoId, 1));
        }
        await using (var allotDb = new AppDbContext(options))
            await new IpoService(allotDb).AllotAsync(ipoId);

        await using var verify = new AppDbContext(options);
        var balance = await verify.Users.Where(user => applicantIds.Contains(user.Id)).SumAsync(user => user.WalletBalance);
        var allocated = await verify.IpoApplications.Where(application => application.IpoId == ipoId)
            .SumAsync(application => application.SharesAllotted);
        var zeroShares = await verify.IpoApplications.CountAsync(application => application.IpoId == ipoId && application.SharesAllotted == 0);
        var refund = await verify.LedgerEntries.Where(entry => entry.Type == "IpoRefund" && entry.ReferenceId.StartsWith("IPO-REFUND-PAID-"))
            .SumAsync(entry => entry.Amount);
        var applicantCashLedger = await verify.LedgerEntries.Where(entry => applicantIds.Contains(entry.UserId))
            .SumAsync(entry => entry.Amount);
        if (allocated != 1 || zeroShares != 1 || refund != 10m || balance != 30m || applicantCashLedger != balance)
            throw new Exception($"Applied oversubscription must reconcile deposited cash, allotment, and zero-share refund; got shares={allocated}, zero shares={zeroShares}, refund={refund}, balance={balance}, ledger={applicantCashLedger}.");
        Console.WriteLine("PASS: real mock-bank deposits and IPO applications conserve applicant cash through zero-share refund");
    }

    private static async Task CheckCase(DbContextOptions<AppDbContext> options, int companyId,
        string symbol, long offered, long[] requests, long expectedAllotted, decimal expectedRefund,
        int expectedZeroShares = 0)
    {
        int ipoId;
        await using (var seed = new AppDbContext(options))
        {
            var applicants = requests.Select((_, index) => new User
            {
                FullName = $"{symbol} Applicant {index}",
                Email = $"{symbol.ToLowerInvariant()}-{index}@fictional.invalid",
                Role = UserRole.Investor,
                WalletBalance = 0m
            }).ToArray();
            seed.Users.AddRange(applicants);
            var ipo = new Ipo
            {
                CompanyUserId = companyId,
                CompanyName = $"{symbol} Fictional Company",
                Symbol = symbol,
                Sector = "Fixture",
                TotalShares = offered,
                PricePerShare = 10m,
                Status = IpoStatus.Open,
                ProposedOpenDate = DateTime.UtcNow.Date,
                OpenDate = DateTime.UtcNow.Date
            };
            seed.Ipos.Add(ipo);
            await seed.SaveChangesAsync();
            ipoId = ipo.Id;
            seed.IpoApplications.AddRange(applicants.Select((user, index) => new IpoApplication
            {
                IpoId = ipo.Id,
                UserId = user.Id,
                SharesRequested = requests[index],
                AmountPaid = requests[index] * 10m,
                AppliedAt = DateTime.UtcNow.AddSeconds(index)
            }));
            await seed.SaveChangesAsync();
        }

        await using (var allot = new AppDbContext(options))
        {
            var first = await new IpoService(allot).AllotAsync(ipoId);
            var retry = await new IpoService(allot).AllotAsync(ipoId);
            if (first.SharesAllotted != expectedAllotted || retry != first)
                throw new Exception($"{symbol}: allotment retry changed the result or supplied wrong shares.");
        }

        await using var verify = new AppDbContext(options);
        var allocated = await verify.IpoApplications.Where(a => a.IpoId == ipoId).SumAsync(a => a.SharesAllotted);
        var zeroShares = await verify.IpoApplications.CountAsync(a => a.IpoId == ipoId && a.SharesAllotted == 0);
        var refunded = await verify.LedgerEntries
            .Where(e => e.Type == "IpoRefund" && e.ReferenceId.StartsWith($"IPO-REFUND-{symbol}-"))
            .SumAsync(e => e.Amount);
        if (allocated != expectedAllotted || allocated > offered || refunded != expectedRefund || zeroShares != expectedZeroShares)
            throw new Exception($"{symbol}: expected allotted={expectedAllotted}, zero shares={expectedZeroShares}, refund={expectedRefund}; got allotted={allocated}, zero shares={zeroShares}, refund={refunded}.");
        if (await verify.Stocks.CountAsync(s => s.Symbol == symbol) != 1)
            throw new Exception($"{symbol}: retry duplicated listing.");
        Console.WriteLine($"PASS: {symbol} allocation conserves supply, refunds correctly, and retries once");
    }
}
