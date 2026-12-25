using System.Reflection;
using Microsoft.EntityFrameworkCore;
using StockExchange.Application;
using StockExchange.Application.Contracts;
using StockExchange.Application.Services;
using StockExchange.Domain.Entities;
using StockExchange.Domain.Enums;
using StockExchange.Infrastructure;

internal static class DepositIdempotencyTests
{
    internal static async Task RunAsync(DbContextOptions<AppDbContext> options)
    {
        var constructor = typeof(DepositRequest).GetConstructor(
            [typeof(decimal), typeof(string), typeof(string), typeof(string)]);
        if (constructor is null)
            throw new Exception("Mock bank deposits need an optional durable idempotency key.");

        int userId;
        await using (var seed = new AppDbContext(options))
        {
            var user = new User
            {
                FullName = "Zero-start Deposit Fixture",
                Email = "deposit-idempotency@fictional.invalid",
                Role = UserRole.Investor,
                WalletBalance = 0m
            };
            seed.Users.Add(user);
            await seed.SaveChangesAsync();
            userId = user.Id;
        }

        await using (var db = new AppDbContext(options))
        {
            var wallet = new WalletService(db);
            var request = (DepositRequest)constructor.Invoke([25m, "BankTransfer", null, "FEXP-TEST-FUND-1"]);
            var first = await wallet.DepositAsync(userId, request);
            var retry = await wallet.DepositAsync(userId, request);
            if (retry.Id != first.Id || retry.ReferenceId != first.ReferenceId)
                throw new Exception("A repeated idempotency key must return the original bank deposit.");

            try
            {
                await wallet.DepositAsync(userId,
                    (DepositRequest)constructor.Invoke([26m, "BankTransfer", null, "FEXP-TEST-FUND-1"]));
                throw new Exception("Reusing a deposit idempotency key with a different amount must fail closed.");
            }
            catch (AppProblem problem) when (problem.StatusCode == 409) { }
        }

        await using var verify = new AppDbContext(options);
        if (await verify.Users.Where(u => u.Id == userId).Select(u => u.WalletBalance).SingleAsync() != 25m ||
            await verify.Deposits.CountAsync(d => d.UserId == userId) != 1 ||
            await verify.LedgerEntries.CountAsync(e => e.UserId == userId && e.Type == "Deposit") != 1)
            throw new Exception("Retry or key conflict changed the balance, deposit, or ledger more than once.");
        Console.WriteLine("PASS: mock bank deposit retries are durable and amount conflicts do not top up");
    }
}
