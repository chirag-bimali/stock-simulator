using Microsoft.EntityFrameworkCore;
using StockExchange.Application.Contracts;
using StockExchange.Domain;
using StockExchange.Domain.Entities;
using StockExchange.Domain.Enums;

namespace StockExchange.Application.Services;

/// <summary>Mock bank deposits, provider settlements, and the investor's cash ledger.</summary>
public class WalletService
{
    private readonly IAppDatabase _db;

    public WalletService(IAppDatabase db)
    {
        _db = db;
    }

    /// <summary>The generic immediate-credit route is intentionally limited to the mock bank option.</summary>
    public Task<DepositView> DepositAsync(int userId, DepositRequest request) =>
        CreditAsync(userId, request.Amount, ParseMethod(request.Method), request.IdempotencyKey, null);

    public Task<DepositView> GrantAutomatedFundsAsync(int adminId, int userId, AutomatedGrantRequest request)
    {
        if (request.RequestId == Guid.Empty) throw new AppProblem("A grant request ID is required.");
        return CreditAsync(userId, request.Amount, PaymentMethod.AdminGrant, $"grant-{request.RequestId:N}", adminId);
    }

    private async Task<DepositView> CreditAsync(int userId, decimal value, PaymentMethod method, string? idempotencyKey, int? adminId)
    {
        var amount = Input.PositiveAmount(value, "Amount");
        var key = string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey.Trim();
        if (key is { Length: > 128 }) throw new AppProblem("Idempotency key is too long.");
        var now = BusinessClock.UtcNow;
        var reference = $"DEP-{Guid.NewGuid():N}";
        Deposit? deposit = null;

        await _db.InTransactionAsync(async () =>
        {
            await _db.LockWalletAsync(userId);
            var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId)
                       ?? throw new AppProblem("User not found.", 404);
            if (method == PaymentMethod.AdminGrant && (!user.IsAutomated || user.IsBot || user.Role != UserRole.Investor))
                throw new AppProblem("Grants are only for marked automated investors.");
            if (method == PaymentMethod.BankTransfer && user.IsAutomated)
                throw new AppProblem("An admin must fund this automated investor.", 403);

            if (key != null)
            {
                var prior = await _db.BankTransferRequests
                    .FirstOrDefaultAsync(r => r.UserId == userId && r.IdempotencyKey == key);
                if (prior != null)
                {
                    if (prior.Amount != amount)
                        throw new AppProblem("This idempotency key was already used for a different amount.", 409);
                    deposit = await _db.Deposits.FirstOrDefaultAsync(d => d.Id == prior.DepositId && d.UserId == userId)
                               ?? throw new AppProblem("The original bank deposit could not be found.", 409);
                    if (deposit.Method != method) throw new AppProblem("This request ID belongs to another credit.", 409);
                    return true;
                }
            }

            if (!await CanCreditAsync(_db, user, amount))
                throw new AppProblem("Deposit would exceed the maximum wallet balance.");
            user.WalletBalance += amount;
            deposit = new Deposit
            {
                UserId = userId,
                Amount = amount,
                Method = method,
                Status = DepositStatus.Completed,
                ReferenceId = reference,
                MadeAt = now
            };
            _db.Deposits.Add(deposit);
            await _db.SaveChangesAsync();

            _db.LedgerEntries.Add(new LedgerEntry
            {
                UserId = userId,
                Type = method == PaymentMethod.AdminGrant ? "AdminGrant" : "Deposit",
                Description = method == PaymentMethod.AdminGrant ? $"Virtual funds granted by admin #{adminId}" : $"Added {amount:N2} via mock bank transfer",
                Amount = amount,
                BalanceAfter = user.WalletBalance,
                ReferenceId = reference,
                HappenedAt = now
            });
            if (key != null)
            {
                _db.BankTransferRequests.Add(new BankTransferRequest
                {
                    UserId = userId,
                    IdempotencyKey = key,
                    DepositId = deposit.Id,
                    Amount = amount,
                    CreatedAt = now
                });
            }
            await _db.SaveChangesAsync();
            return true;
        });

        return ToDepositView(deposit!);
    }

    /// <summary>
    /// Adds one provider-verified sandbox payment. The row locks and unique settlement indexes make
    /// wallet, deposit, ledger and attempt updates one atomic, idempotent database transaction.
    /// </summary>
    public async Task<PaymentAttempt> CreditProviderPaymentAsync(int paymentAttemptId, string providerTransactionId)
    {
        if (string.IsNullOrWhiteSpace(providerTransactionId))
            throw new AppProblem("The provider receipt is missing.", 400);

        var userId = await _db.PaymentAttempts.Where(a => a.Id == paymentAttemptId)
            .Select(a => (int?)a.UserId).SingleOrDefaultAsync()
            ?? throw new AppProblem("Payment attempt not found.", 404);
        PaymentAttempt? settled = null;

        await _db.InTransactionAsync(async () =>
        {
            // Serialize different credits to this wallet, then serialize callbacks for this attempt.
            await _db.LockWalletAsync(userId);
            await _db.LockPaymentAttemptAsync(paymentAttemptId);
            var attempt = await _db.PaymentAttempts.SingleOrDefaultAsync(a => a.Id == paymentAttemptId)
                          ?? throw new AppProblem("Payment attempt not found.", 404);
            if (attempt.UserId != userId)
                throw new AppProblem("Payment attempt owner changed.", 409);
            if (attempt.Status == PaymentAttemptStatus.Completed)
            {
                settled = attempt;
                return true;
            }
            if (attempt.Status != PaymentAttemptStatus.Pending)
                throw new AppProblem("This payment attempt is no longer pending.", 409);

            var user = await _db.Users.SingleOrDefaultAsync(u => u.Id == userId)
                       ?? throw new AppProblem("User not found.", 404);
            var amount = attempt.AmountPaisa / 100m;
            var method = attempt.Provider == PaymentProvider.ESewa ? PaymentMethod.ESewaSandbox : PaymentMethod.Khalti;
            var now = BusinessClock.UtcNow;
            var reference = $"{attempt.Provider}-{providerTransactionId}";
            if (!await CanCreditAsync(_db, user, amount))
                throw new AppProblem("Deposit would exceed the maximum wallet balance.");
            user.WalletBalance += amount;
            attempt.Status = PaymentAttemptStatus.Completed;
            attempt.ProviderTransactionId = providerTransactionId;
            attempt.UpdatedAt = now;
            _db.PaymentSettlements.Add(new PaymentSettlement
            {
                PaymentAttemptId = attempt.Id,
                UserId = userId,
                Provider = attempt.Provider,
                ProviderTransactionId = providerTransactionId,
                SettledAt = now
            });
            _db.Deposits.Add(new Deposit
            {
                UserId = userId,
                Amount = amount,
                Method = method,
                Status = DepositStatus.Completed,
                ReferenceId = reference,
                MadeAt = now
            });
            _db.LedgerEntries.Add(new LedgerEntry
            {
                UserId = userId,
                Type = "Deposit",
                Description = $"Added {amount:N2} via {ProviderName(attempt.Provider)} sandbox",
                Amount = amount,
                BalanceAfter = user.WalletBalance,
                ReferenceId = reference,
                HappenedAt = now
            });
            await _db.SaveChangesAsync();
            settled = attempt;
            return true;
        });

        return settled!;
    }

    // Called with the wallet locked. Leave room to return cash already held by the exchange.
    internal static async Task<bool> CanCreditAsync(IAppDatabase db, User user, decimal amount)
    {
        var room = Input.MaxMoney - user.WalletBalance - amount;
        if (room < 0) return false;
        var orderHolds = await db.Orders.Where(o => o.UserId == user.Id && o.Side == OrderSide.Buy &&
            (o.Status == OrderStatus.Open || o.Status == OrderStatus.PartiallyFilled)).SumAsync(o => o.ReservedCash);
        var ipoHolds = await db.IpoApplications.Where(a => a.UserId == user.Id && a.Status == IpoApplicationStatus.Applied)
            .SumAsync(a => a.AmountPaid);
        return orderHolds + ipoHolds <= room;
    }

    public async Task<PaymentAttempt?> GetPaymentAttemptAsync(int userId, int paymentAttemptId) =>
        await _db.PaymentAttempts.AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == paymentAttemptId && a.UserId == userId);

    public async Task<List<PaymentAttempt>> GetOpenPaymentAttemptsAsync(int userId) =>
        await _db.PaymentAttempts.AsNoTracking()
            .Where(a => a.UserId == userId && a.Status != PaymentAttemptStatus.Completed)
            .OrderByDescending(a => a.CreatedAt)
            .Take(20)
            .ToListAsync();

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

    public static PaymentAttemptView ToAttemptView(PaymentAttempt attempt, int maxStatusChecks) =>
        new(attempt.Id, ProviderName(attempt.Provider), attempt.AmountPaisa / 100m, attempt.Status.ToString(),
            attempt.CreatedAt, attempt.LastCheckedAt, Math.Max(0, maxStatusChecks - attempt.StatusCheckCount));

    private static PaymentMethod ParseMethod(string? text)
    {
        if (string.Equals(text, "BankTransfer", StringComparison.OrdinalIgnoreCase))
            return PaymentMethod.BankTransfer;
        throw new AppProblem("Only mock bank transfer can be completed through this route. Use a provider checkout for eSewa or Khalti.");
    }

    private static string ProviderName(PaymentProvider provider) =>
        provider == PaymentProvider.ESewa ? "eSewa" : "Khalti";

    private static DepositView ToDepositView(Deposit d) =>
        new(d.Id, d.Amount, d.Method.ToString(), d.Status.ToString(), d.ReferenceId, d.MadeAt);
}
