using Microsoft.EntityFrameworkCore;
using StockExchange.Application.Contracts;
using StockExchange.Domain;
using StockExchange.Domain.Entities;
using StockExchange.Domain.Enums;

namespace StockExchange.Application.Services;

/// <summary>Wallet top-ups through fake eSewa or fake bank transfer, plus the cash ledger.</summary>
public class WalletService
{
    private readonly IAppDatabase _db;

    public WalletService(IAppDatabase db)
    {
        _db = db;
    }

    public async Task<DepositView> DepositAsync(int userId, DepositRequest request)
    {
        var amount = Input.PositiveAmount(request.Amount, "Amount");
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId)
                   ?? throw new AppProblem("User not found.", 404);

        var method = ParseMethod(request.Method);

        var now = BusinessClock.UtcNow;
        var reference = $"DEP-{now:yyyyMMddHHmmssfff}-{user.Id}";
        user.WalletBalance += amount;

        var deposit = new Deposit
        {
            UserId = userId,
            Amount = amount,
            Method = method,
            Status = DepositStatus.Completed,
            ReferenceId = reference,
            MadeAt = now
        };
        _db.Deposits.Add(deposit);

        _db.LedgerEntries.Add(new LedgerEntry
        {
            UserId = userId,
            Type = "Deposit",
            Description = $"Added {amount:N2} via {MethodName(method)}",
            Amount = amount,
            BalanceAfter = user.WalletBalance,
            ReferenceId = reference,
            HappenedAt = deposit.MadeAt
        });

        await _db.SaveChangesAsync();

        return new DepositView(deposit.Id, deposit.Amount, deposit.Method.ToString(), deposit.Status.ToString(),
            deposit.ReferenceId, deposit.MadeAt);
    }

    /// <summary>
    /// Adds money after an eSewa ePay v2 payment was verified.
    /// The transaction id is used as the receipt number, and the same payment is never added twice.
    /// </summary>
    public async Task<DepositView?> CreditEsewaAsync(int userId, decimal amount, string transactionUuid, string transactionCode)
    {
        // Already credited? Then do nothing (eSewa can send the same callback twice).
        if (await _db.LedgerEntries.AnyAsync(e => e.ReferenceId == transactionUuid))
            return null;

        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId)
                   ?? throw new AppProblem("User not found.", 404);

        user.WalletBalance += amount;

        var now = BusinessClock.UtcNow;
        var deposit = new Deposit
        {
            UserId = userId,
            Amount = amount,
            Method = PaymentMethod.ESewa,
            Status = DepositStatus.Completed,
            ReferenceId = transactionUuid,
            MadeAt = now
        };
        _db.Deposits.Add(deposit);

        _db.LedgerEntries.Add(new LedgerEntry
        {
            UserId = userId,
            Type = "Deposit",
            Description = $"Added {amount:N2} via eSewa (code {transactionCode})",
            Amount = amount,
            BalanceAfter = user.WalletBalance,
            ReferenceId = transactionUuid,
            HappenedAt = deposit.MadeAt
        });

        await _db.SaveChangesAsync();

        return new DepositView(deposit.Id, deposit.Amount, deposit.Method.ToString(), deposit.Status.ToString(),
            deposit.ReferenceId, deposit.MadeAt);
    }

    public async Task<WalletView> GetWalletAsync(int userId)
    {
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId)
                   ?? throw new AppProblem("User not found.", 404);

        var deposits = await _db.Deposits
            .Where(d => d.UserId == userId)
            .OrderByDescending(d => d.MadeAt)
            .Take(50)
            .ToListAsync();

        return new WalletView(user.WalletBalance, deposits.Select(ToDepositView).ToList());
    }

    public async Task<List<LedgerEntryView>> GetLedgerAsync(int userId)
    {
        return await _db.LedgerEntries
            .Where(e => e.UserId == userId)
            .OrderByDescending(e => e.HappenedAt)
            .Take(200)
            .Select(e => new LedgerEntryView(e.Id, e.Type, e.Description, e.Amount, e.BalanceAfter, e.ReferenceId, e.HappenedAt))
            .ToListAsync();
    }

    private static PaymentMethod ParseMethod(string? text)
    {
        if (string.Equals(text, "BankTransfer", StringComparison.OrdinalIgnoreCase))
            return PaymentMethod.BankTransfer;
        if (string.Equals(text, "ESewa", StringComparison.OrdinalIgnoreCase) || string.Equals(text, "eSewa", StringComparison.OrdinalIgnoreCase))
            return PaymentMethod.ESewa;
        throw new AppProblem("Please choose either eSewa or bank transfer.");
    }

    private static string MethodName(PaymentMethod method) =>
        method == PaymentMethod.ESewa ? "eSewa" : "bank transfer";

    private static DepositView ToDepositView(Deposit d) =>
        new(d.Id, d.Amount, d.Method.ToString(), d.Status.ToString(), d.ReferenceId, d.MadeAt);
}
