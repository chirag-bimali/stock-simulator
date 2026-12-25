using Microsoft.EntityFrameworkCore;
using StockExchange.Application.Contracts;
using StockExchange.Domain;
using StockExchange.Domain.Entities;
using StockExchange.Domain.Enums;

namespace StockExchange.Application.Services;

/// <summary>
/// The IPO process from start to finish:
/// a company representative submits an application, the officer verifies it (or rejects it with a reason),
/// the IPO opens to investors on its opening date, and the officer runs the allotment.
/// </summary>
public class IpoService
{
    private readonly IAppDatabase _db;

    public IpoService(IAppDatabase db)
    {
        _db = db;
    }

    // ---------- Company side ----------

    /// <summary>A company representative applies for an IPO. It waits for the officer's review.</summary>
    public async Task<IpoView> SubmitAsync(int userId, SubmitIpoRequest request)
    {
        var fields = await CleanFieldsAsync(request, ignoreIpoId: null);
        EnsureProposedDateNotPast(fields.ProposedOpenDate);

        var ipo = new Ipo
        {
            CompanyUserId = userId,
            CompanyName = fields.CompanyName,
            Symbol = fields.Symbol,
            Sector = fields.Sector,
            Description = fields.Description,
            ContactEmail = fields.ContactEmail,
            ContactPhone = fields.ContactPhone,
            TotalShares = fields.TotalShares,
            PricePerShare = fields.PricePerShare,
            ProposedOpenDate = fields.ProposedOpenDate,
            Status = IpoStatus.Submitted,
            SubmittedAt = BusinessClock.UtcNow
        };
        _db.Ipos.Add(ipo);
        await _db.SaveChangesAsync();

        return ToView(ipo, null);
    }

    /// <summary>The company edits its own application while it is Submitted or Rejected. A rejected one goes back for review.</summary>
    public async Task<IpoView> UpdateAsync(int userId, int ipoId, SubmitIpoRequest request)
    {
        var ipo = await _db.Ipos.FirstOrDefaultAsync(i => i.Id == ipoId && i.CompanyUserId == userId)
                  ?? throw new AppProblem("IPO application not found.", 404);

        if (ipo.Status != IpoStatus.Submitted && ipo.Status != IpoStatus.Rejected)
            throw new AppProblem("This application has been verified and can no longer be edited.");

        var fields = await CleanFieldsAsync(request, ignoreIpoId: ipo.Id);
        EnsureProposedDateNotPast(fields.ProposedOpenDate);
        ApplyFields(ipo, fields);

        if (ipo.Status == IpoStatus.Rejected)
        {
            // Sending it back to the officer's desk for another look.
            ipo.Status = IpoStatus.Submitted;
            ipo.RejectionReason = "";
            ipo.ReviewedAt = null;
            ipo.SubmittedAt = BusinessClock.UtcNow;
        }

        await _db.SaveChangesAsync();
        return ToView(ipo, null);
    }

    public async Task<List<IpoView>> GetMyApplicationsAsync(int userId)
    {
        var ipos = await _db.Ipos.Where(i => i.CompanyUserId == userId).OrderByDescending(i => i.SubmittedAt).ToListAsync();
        return ipos.Select(i => ToView(i, null)).ToList();
    }

    // ---------- Officer side ----------

    /// <summary>Every application and IPO, for the officer's desk.</summary>
    public async Task<List<IpoView>> GetAllIposAsync()
    {
        var ipos = await _db.Ipos.OrderByDescending(i => i.SubmittedAt).ToListAsync();
        return ipos.Select(i => ToView(i, null)).ToList();
    }

    /// <summary>Verifies an application (or re-schedules an upcoming one) with the final details and opening date.</summary>
    public async Task<IpoView> ApproveAsync(int ipoId, ReviewIpoRequest request)
    {
        var ipo = await _db.Ipos.FirstOrDefaultAsync(i => i.Id == ipoId)
                  ?? throw new AppProblem("IPO application not found.", 404);

        if (ipo.Status != IpoStatus.Submitted && ipo.Status != IpoStatus.Upcoming)
            throw new AppProblem("Only submitted or upcoming applications can be verified.");

        var fields = await CleanFieldsAsync(new SubmitIpoRequest(
            request.CompanyName, request.Symbol, request.Sector, request.Description,
            request.TotalShares, request.PricePerShare, request.OpenDate,
            ipo.ContactEmail, ipo.ContactPhone), ignoreIpoId: ipo.Id);

        ApplyFields(ipo, fields, includeProposedDate: false);
        ipo.ReviewedAt = BusinessClock.UtcNow;

        var openDate = AsUtcDate(request.OpenDate);
        if (openDate <= BusinessClock.UtcNow)
        {
            // Today or already past: open straight away.
            OpenNow(ipo);
        }
        else
        {
            ipo.Status = IpoStatus.Upcoming;
            ipo.OpenDate = openDate;
        }

        await _db.SaveChangesAsync();
        return ToView(ipo, null);
    }

    /// <summary>Sends an application back to the company with a written reason.</summary>
    public async Task<IpoView> RejectAsync(int ipoId, RejectIpoRequest request)
    {
        var ipo = await _db.Ipos.FirstOrDefaultAsync(i => i.Id == ipoId)
                  ?? throw new AppProblem("IPO application not found.", 404);
        if (ipo.Status != IpoStatus.Submitted)
            throw new AppProblem("Only submitted applications can be rejected.");

        var reason = Input.RequiredText(request.Reason, "Rejection reason");
        ipo.Status = IpoStatus.Rejected;
        ipo.RejectionReason = reason;
        ipo.ReviewedAt = BusinessClock.UtcNow;
        await _db.SaveChangesAsync();
        return ToView(ipo, null);
    }

    /// <summary>Lets the officer open a verified IPO before its scheduled date.</summary>
    public async Task<IpoView> ReleaseAsync(int ipoId)
    {
        var ipo = await _db.Ipos.FirstOrDefaultAsync(i => i.Id == ipoId)
                  ?? throw new AppProblem("IPO application not found.", 404);
        if (ipo.Status != IpoStatus.Upcoming)
            throw new AppProblem("Only verified IPOs waiting for their date can be released early.");

        OpenNow(ipo);
        await _db.SaveChangesAsync();
        return ToView(ipo, null);
    }

    /// <summary>Opens every verified IPO whose opening date has arrived. Called by a small background worker.</summary>
    public async Task<int> OpenDueIposAsync()
    {
        var now = BusinessClock.UtcNow;
        var due = await _db.Ipos
            .Where(i => i.Status == IpoStatus.Upcoming && i.OpenDate != null && i.OpenDate <= now)
            .ToListAsync();
        foreach (var ipo in due) OpenNow(ipo);
        if (due.Count > 0) await _db.SaveChangesAsync();
        return due.Count;
    }

    /// <summary>Switches a verified IPO to Open and posts a news headline.</summary>
    private void OpenNow(Ipo ipo)
    {
        ipo.Status = IpoStatus.Open;
        ipo.OpenedAt = BusinessClock.UtcNow;
        if (ipo.OpenDate == null || ipo.OpenDate > BusinessClock.UtcNow) ipo.OpenDate = AsUtcDate(BusinessClock.UtcNow);
        _db.NewsItems.Add(new NewsItem
        {
            Headline = $"{ipo.CompanyName} ({ipo.Symbol}) IPO is now open for applications.",
            CreatedAt = BusinessClock.UtcNow
        });
    }

    // ---------- Investor side ----------

    /// <summary>What investors can see: upcoming, open, allotted and closed IPOs. Never unverified ones.</summary>
    public async Task<List<IpoView>> GetPublicIposAsync(int? userId = null)
    {
        var visible = new[] { IpoStatus.Upcoming, IpoStatus.Open, IpoStatus.Allotted, IpoStatus.Closed };
        var ipos = await _db.Ipos.Include(i => i.Applications)
            .Where(i => visible.Contains(i.Status))
            .ToListAsync();
        var myApplications = userId.HasValue
            ? await _db.IpoApplications.Where(a => a.UserId == userId.Value).ToListAsync()
            : new List<IpoApplication>();

        // Upcoming first, then Open, then the finished ones.
        return ipos
            .OrderBy(i => StatusOrder(i.Status))
            .ThenByDescending(i => i.OpenedAt ?? i.OpenDate)
            .Select(i => ToView(i, myApplications.FirstOrDefault(a => a.IpoId == i.Id)))
            .ToList();
    }

    private static int StatusOrder(IpoStatus status) => status switch
    {
        IpoStatus.Upcoming => 0,
        IpoStatus.Open => 1,
        _ => 2
    };

    public async Task<IpoView> GetIpoAsync(int ipoId, int? userId = null, bool includePrivate = false)
    {
        var ipo = await _db.Ipos.Include(i => i.Applications).FirstOrDefaultAsync(i => i.Id == ipoId)
                  ?? throw new AppProblem("IPO not found.", 404);

        if (!includePrivate && (ipo.Status == IpoStatus.Submitted || ipo.Status == IpoStatus.Rejected))
            throw new AppProblem("IPO not found.", 404);

        var mine = userId.HasValue ? ipo.Applications.FirstOrDefault(a => a.UserId == userId.Value) : null;
        return ToView(ipo, mine);
    }

    /// <summary>An investor applies for shares; the money is held until allotment.</summary>
    public Task<IpoView> ApplyAsync(int userId, ApplyIpoRequest request) => _db.InTransactionAsync(async () =>
    {
        var shares = Input.PositiveWholeNumber(request.SharesRequested, "Shares requested");
        var ipo = await LockAndLoadIpoAsync(request.IpoId) ?? throw new AppProblem("IPO not found.", 404);
        await _db.LockWalletAsync(userId);

        if (ipo.Status != IpoStatus.Open)
            throw new AppProblem("This IPO is no longer accepting applications.");

        var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId)
                   ?? throw new AppProblem("User not found.", 404);
        var participant = await _db.StrategyParticipants.FirstOrDefaultAsync(p => p.UserId == userId);
        var isExpansionIpo = await _db.ExpansionIpos.AnyAsync(entry => entry.IpoId == ipo.Id);
        if (isExpansionIpo && participant == null)
            throw new AppProblem("Only registered expansion participants can apply for fictional expansion IPOs.", 403);
        if (participant != null)
        {
            if (!isExpansionIpo || participant.State is not (StrategyParticipantState.ReadyToApply or StrategyParticipantState.Active))
                throw new AppProblem("Expansion participants can apply only to their funded expansion IPOs.", 403);
            if (participant.FundingDepositId is not int depositId ||
                !await _db.Deposits.AnyAsync(d => d.Id == depositId && d.UserId == userId &&
                    d.Method == PaymentMethod.BankTransfer && d.Status == DepositStatus.Completed) ||
                !await _db.LedgerEntries.AnyAsync(e => e.UserId == userId && e.Type == "Deposit" &&
                    _db.Deposits.Any(d => d.Id == depositId && d.ReferenceId == e.ReferenceId)))
                throw new AppProblem("A completed mock bank deposit and ledger entry are required before applying.", 409);
        }

        if (ipo.Applications.Any(a => a.UserId == userId))
            throw new AppProblem("You have already applied for this IPO.");

        var amount = shares * ipo.PricePerShare;
        if (user.WalletBalance < amount)
            throw new AppProblem($"Not enough cash. Applying needs {amount:N2}.");

        user.WalletBalance -= amount;

        var application = new IpoApplication
        {
            IpoId = ipo.Id,
            UserId = userId,
            SharesRequested = shares,
            AmountPaid = amount,
            Status = IpoApplicationStatus.Applied,
            AppliedAt = BusinessClock.UtcNow
        };
        _db.IpoApplications.Add(application);
        ipo.SharesApplied += shares;

        _db.LedgerEntries.Add(new LedgerEntry
        {
            UserId = userId,
            Type = "IpoApplication",
            Description = $"Applied for {shares} {ipo.Symbol} shares at {ipo.PricePerShare:N2}",
            Amount = -amount,
            BalanceAfter = user.WalletBalance,
            ReferenceId = $"IPO-{ipo.Symbol}-{userId}",
            HappenedAt = application.AppliedAt
        });

        await _db.SaveChangesAsync();
        return ToView(ipo, application);
    });

    /// <summary>
    /// Distributes the IPO shares among applicants (an officer's job).
    /// If the IPO is oversubscribed, shares are shared out in proportion and extra money is refunded.
    /// </summary>
    public Task<AllotResultView> AllotAsync(int ipoId) => _db.InTransactionAsync(async () =>
    {
        var ipo = await LockAndLoadIpoAsync(ipoId) ?? throw new AppProblem("IPO not found.", 404);
        if (ipo.Status == IpoStatus.Allotted)
        {
            var refunded = await _db.LedgerEntries
                .Where(e => e.Type == "IpoRefund" && e.ReferenceId.StartsWith($"IPO-REFUND-{ipo.Symbol}-"))
                .SumAsync(e => (decimal?)e.Amount) ?? 0m;
            return new AllotResultView(ipo.Id, ipo.Symbol, ipo.Applications.Count,
                ipo.Applications.Count(a => a.SharesAllotted > 0), ipo.Applications.Sum(a => (decimal)a.SharesAllotted), refunded);
        }
        if (ipo.Status != IpoStatus.Open)
            throw new AppProblem("This IPO has already been allotted or closed.");
        if (ipo.Applications.Count == 0)
            throw new AppProblem("No one has applied for this IPO yet.");

        foreach (var userId in ipo.Applications.Select(a => a.UserId).Distinct().OrderBy(id => id))
            await _db.LockWalletAsync(userId);

        var totalRequested = ipo.Applications.Sum(a => (decimal)a.SharesRequested);
        var allottedInvestors = 0;
        long totalAllotted = 0;
        decimal totalRefunded = 0;
        var allocations = new Dictionary<int, long>();
        if (totalRequested <= ipo.TotalShares)
        {
            foreach (var application in ipo.Applications)
                allocations[application.Id] = application.SharesRequested;
        }
        else
        {
            var remainders = new List<(IpoApplication Application, decimal Remainder)>();
            long allocatedBase = 0;
            foreach (var application in ipo.Applications)
            {
                var fairShare = application.SharesRequested / totalRequested * ipo.TotalShares;
                var baseShare = Math.Min(application.SharesRequested, (long)Math.Floor(fairShare));
                allocations[application.Id] = baseShare;
                allocatedBase += baseShare;
                remainders.Add((application, fairShare - Math.Floor(fairShare)));
            }

            var remaining = ipo.TotalShares - allocatedBase;
            foreach (var (application, _) in remainders
                         .OrderByDescending(item => item.Remainder)
                         .ThenBy(item => item.Application.AppliedAt)
                         .ThenBy(item => item.Application.Id))
            {
                if (remaining <= 0) break;
                if (allocations[application.Id] >= application.SharesRequested) continue;
                allocations[application.Id]++;
                remaining--;
            }
        }

        foreach (var application in ipo.Applications.OrderBy(a => a.Id))
        {
            var allotted = allocations[application.Id];

            application.SharesAllotted = allotted;
            var cost = allotted * ipo.PricePerShare;
            var refund = application.AmountPaid - cost;

            var user = await _db.Users.FirstAsync(u => u.Id == application.UserId);

            if (allotted > 0)
            {
                application.Status = IpoApplicationStatus.Allotted;
                allottedInvestors++;
                totalAllotted += allotted;
            }
            else
            {
                application.Status = IpoApplicationStatus.NotAllotted;
            }

            if (refund > 0)
            {
                user.WalletBalance += refund;
                totalRefunded += refund;
                _db.LedgerEntries.Add(new LedgerEntry
                {
                    UserId = user.Id,
                    Type = "IpoRefund",
                    Description = $"Refund for {ipo.Symbol} IPO application",
                    Amount = refund,
                    BalanceAfter = user.WalletBalance,
                    ReferenceId = $"IPO-REFUND-{ipo.Symbol}-{user.Id}",
                    HappenedAt = BusinessClock.UtcNow
                });
            }
        }

        // Now that shares are decided, list the company on the exchange.
        var stock = new Stock
        {
            Symbol = ipo.Symbol,
            CompanyName = ipo.CompanyName,
            Sector = ipo.Sector,
            CurrentPrice = ipo.PricePerShare,
            PreviousClose = ipo.PricePerShare,
            TotalShares = ipo.TotalShares,
            IsActive = true,
            ListedAt = BusinessClock.UtcNow
        };
        _db.Stocks.Add(stock);
        var expansionIpo = await _db.ExpansionIpos.FirstOrDefaultAsync(entry => entry.IpoId == ipo.Id);
        await _db.SaveChangesAsync();
        if (expansionIpo != null)
        {
            expansionIpo.StockId = stock.Id;
            await _db.SaveChangesAsync();
        }

        // Ordinary listings retain the legacy grant hook; expansion listings never receive free bot shares.
        if (BusinessClock.BotHoldingsEnabled && expansionIpo == null)
            await BotHoldings.GiveBotsSharesAsync(_db, stock);

        // Give each allotted investor their shares at the IPO price.
        foreach (var application in ipo.Applications.Where(a => a.SharesAllotted > 0))
        {
            var holding = await _db.Holdings.FirstOrDefaultAsync(h => h.UserId == application.UserId && h.StockId == stock.Id);
            if (holding == null)
            {
                _db.Holdings.Add(new Holding
                {
                    UserId = application.UserId,
                    StockId = stock.Id,
                    Quantity = application.SharesAllotted,
                    AverageBuyPrice = ipo.PricePerShare
                });
            }
            else
            {
                var oldValue = holding.AverageBuyPrice * holding.Quantity;
                holding.Quantity += application.SharesAllotted;
                holding.AverageBuyPrice = Math.Round((oldValue + application.SharesAllotted * ipo.PricePerShare) / holding.Quantity, 2);
            }
        }

        ipo.Status = IpoStatus.Allotted;
        ipo.AllottedAt = BusinessClock.UtcNow;
        await _db.SaveChangesAsync();

        _db.NewsItems.Add(new NewsItem
        {
            Headline = $"{ipo.CompanyName} ({ipo.Symbol}) listed after IPO allotment.",
            CreatedAt = BusinessClock.UtcNow
        });
        await _db.SaveChangesAsync();

        return new AllotResultView(ipo.Id, ipo.Symbol, ipo.Applications.Count, allottedInvestors,
            totalAllotted, totalRefunded);
    });

    public Task CloseAsync(int ipoId) => _db.InTransactionAsync(async () =>
    {
        var ipo = await LockAndLoadIpoAsync(ipoId) ?? throw new AppProblem("IPO not found.", 404);
        if (ipo.Status != IpoStatus.Open)
            throw new AppProblem("This IPO is already finished.");
        foreach (var userId in ipo.Applications.Select(a => a.UserId).Distinct().OrderBy(id => id))
            await _db.LockWalletAsync(userId);

        // Refund every applicant.
        foreach (var application in ipo.Applications)
        {
            var user = await _db.Users.FirstAsync(u => u.Id == application.UserId);
            user.WalletBalance += application.AmountPaid;
            application.Status = IpoApplicationStatus.NotAllotted;
            _db.LedgerEntries.Add(new LedgerEntry
            {
                UserId = user.Id,
                Type = "IpoRefund",
                Description = $"Refund for closed {ipo.Symbol} IPO",
                Amount = application.AmountPaid,
                BalanceAfter = user.WalletBalance,
                ReferenceId = $"IPO-CLOSE-{ipo.Symbol}-{user.Id}",
                HappenedAt = BusinessClock.UtcNow
            });
        }

        ipo.Status = IpoStatus.Closed;
        await _db.SaveChangesAsync();
        return true;
    });

    private Task<Ipo?> LockAndLoadIpoAsync(int ipoId) =>
        _db.Ipos.FromSqlInterpolated($"SELECT * FROM \"Ipos\" WHERE \"Id\" = {ipoId} FOR UPDATE")
            .Include(i => i.Applications)
            .SingleOrDefaultAsync();

    /// <summary>Who applied for one IPO, for the officer's list.</summary>
    public async Task<List<IpoApplicantRowView>> GetApplicantsAsync(int ipoId)
    {
        if (!await _db.Ipos.AnyAsync(i => i.Id == ipoId))
            throw new AppProblem("IPO not found.", 404);

        var applications = await _db.IpoApplications
            .Where(a => a.IpoId == ipoId)
            .OrderBy(a => a.AppliedAt)
            .ToListAsync();
        var userIds = applications.Select(a => a.UserId).ToList();
        var users = await _db.Users.Where(u => userIds.Contains(u.Id)).ToListAsync();
        var names = users.ToDictionary(u => u.Id, u => u.FullName);

        return applications
            .Select(a => new IpoApplicantRowView(a.Id, names.GetValueOrDefault(a.UserId, "Unknown"),
                a.SharesRequested, a.SharesAllotted, a.AmountPaid, a.Status.ToString(), a.AppliedAt))
            .ToList();
    }

    // ---------- Helpers ----------

    private record CleanIpoFields(
        string CompanyName, string Symbol, string Sector, string Description,
        string ContactEmail, string ContactPhone, long TotalShares, decimal PricePerShare, DateTime ProposedOpenDate);

    /// <summary>Checks the shared application fields and makes sure the symbol is free.</summary>
    private async Task<CleanIpoFields> CleanFieldsAsync(SubmitIpoRequest request, int? ignoreIpoId)
    {
        var companyName = Input.RequiredText(request.CompanyName, "Company name");
        var symbol = Input.RequiredText(request.Symbol, "Symbol").ToUpperInvariant();
        var sector = Input.RequiredText(request.Sector, "Sector");
        var description = (request.Description ?? "").Trim();
        var totalShares = Input.PositiveWholeNumber(request.TotalShares, "Total shares");
        var price = Input.PositiveAmount(request.PricePerShare, "Price per share");

        if (symbol.Length > 12)
            throw new AppProblem("Symbol should be short (12 characters or fewer).");

        // One live application per symbol: submitted, upcoming or open.
        var liveStatuses = new[] { IpoStatus.Submitted, IpoStatus.Upcoming, IpoStatus.Open };
        var id = ignoreIpoId ?? 0;
        if (await _db.Ipos.AnyAsync(i => i.Symbol == symbol && i.Id != id && liveStatuses.Contains(i.Status)))
            throw new AppProblem($"An IPO with the symbol {symbol} is already active.");
        if (await _db.Stocks.AnyAsync(s => s.Symbol == symbol))
            throw new AppProblem($"A listed stock already uses the symbol {symbol}.");

        return new CleanIpoFields(companyName, symbol, sector, description,
            (request.ContactEmail ?? "").Trim(), (request.ContactPhone ?? "").Trim(),
            totalShares, price, AsUtcDate(request.ProposedOpenDate));
    }

    private static void EnsureProposedDateNotPast(DateTime proposedOpenDate)
    {
        if (proposedOpenDate < BusinessClock.UtcNow.Date)
            throw new AppProblem("Proposed opening date cannot be in the past.");
    }

    private static void ApplyFields(Ipo ipo, CleanIpoFields fields, bool includeProposedDate = true)
    {
        ipo.CompanyName = fields.CompanyName;
        ipo.Symbol = fields.Symbol;
        ipo.Sector = fields.Sector;
        ipo.Description = fields.Description;
        ipo.ContactEmail = fields.ContactEmail;
        ipo.ContactPhone = fields.ContactPhone;
        ipo.TotalShares = fields.TotalShares;
        ipo.PricePerShare = fields.PricePerShare;
        if (includeProposedDate) ipo.ProposedOpenDate = fields.ProposedOpenDate;
    }

    /// <summary>Dates are stored as midnight UTC so "opening date" means the start of that day.</summary>
    private static DateTime AsUtcDate(DateTime date) => DateTime.SpecifyKind(date.Date, DateTimeKind.Utc);

    public static IpoView ToView(Ipo ipo, IpoApplication? mine) =>
        new(ipo.Id, ipo.CompanyName, ipo.Symbol, ipo.Sector, ipo.Description,
            ipo.ContactEmail, ipo.ContactPhone,
            ipo.TotalShares, ipo.SharesApplied, ipo.PricePerShare, ipo.Status.ToString(),
            ipo.SubmittedAt, ipo.ProposedOpenDate, ipo.OpenDate, ipo.OpenedAt, ipo.AllottedAt,
            ipo.RejectionReason,
            mine?.SharesRequested ?? 0, mine?.SharesAllotted ?? 0,
            mine?.Status.ToString() ?? "");
}
