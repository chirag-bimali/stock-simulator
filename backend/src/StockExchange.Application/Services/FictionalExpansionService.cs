using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using StockExchange.Application.Contracts;
using StockExchange.Domain;
using StockExchange.Domain.Entities;
using StockExchange.Domain.Enums;

namespace StockExchange.Application.Services;

public sealed record FictionalExpansionStatus(
    bool Enabled,
    bool Stopped,
    int LegacyActorsWithOpenOrders,
    int ReservedExpansionActors,
    int ActiveParticipants,
    int WaitingParticipants,
    int OpenStrategyOrders,
    string Detail);

public sealed record ExpansionDrainResult(int CancelledOrders, int AlreadyFinishedOrders, FictionalExpansionStatus Status);

/// <summary>Provisions only the reserved fictional IPO cohort and its zero-start simulated investors.</summary>
public sealed class FictionalExpansionService
{
    private sealed record RosterMember(int Index, string Name, string Email, string Style);
    private sealed record PilotIpo(string Symbol, string CompanyName, string CompanyEmail, string Sector, decimal Price);

    private static readonly RosterMember[] Roster =
    [
        new(0, "Fictional Expansion Market Maker", "fexp-maker@simulation.invalid", "MarketMaker"),
        new(1, "Fictional Expansion Momentum One", "fexp-momentum-one@simulation.invalid", "Momentum"),
        new(2, "Fictional Expansion Contrarian One", "fexp-contrarian-one@simulation.invalid", "Contrarian"),
        new(3, "Fictional Expansion Momentum Two", "fexp-momentum-two@simulation.invalid", "Momentum"),
        new(4, "Fictional Expansion Contrarian Two", "fexp-contrarian-two@simulation.invalid", "Contrarian")
    ];

    private static readonly PilotIpo[] PilotIpos =
    [
        new(FictionalExpansionOptions.FirstSymbol, "Fictional Expansion One Ltd", "fexp-company-one@simulation.invalid", "Fictional Materials", 10m),
        new(FictionalExpansionOptions.SecondSymbol, "Fictional Expansion Two Ltd", "fexp-company-two@simulation.invalid", "Fictional Services", 12m)
    ];

    private readonly IAppDatabase _db;
    private readonly IpoService _ipos;
    private readonly WalletService _wallet;
    private readonly FictionalExpansionOptions _options;

    public FictionalExpansionService(IAppDatabase db, IpoService ipos, WalletService wallet,
        FictionalExpansionOptions options)
    {
        _db = db;
        _ipos = ipos;
        _wallet = wallet;
        _options = options;
        _options.Validate();
    }

    /// <summary>Idempotently opens the two pilot IPOs, funds eligible applicants, and allots after everyone applies.</summary>
    public Task<FictionalExpansionStatus> EnsureTestPilotAsync() => _db.InTransactionAsync(async () =>
    {
        if (!_options.Enabled)
            return await GetStatusCoreAsync("Expansion is disabled; no provisioning or trading ran.");

        await _db.LockExpansionStrategyAsync();
        var control = await _db.ExpansionControls.FirstOrDefaultAsync(row => row.Id == 1);
        if (control?.Stopped == true)
            return await GetStatusCoreAsync(control.Detail);

        var pilotIpos = await EnsurePilotIposAsync();
        var participants = await _db.StrategyParticipants.OrderBy(p => p.RosterIndex).ToListAsync();
        var legacyActors = await CountLegacyActorsWithOpenOrdersAsync();
        var occupied = participants.Count(p => p.State != StrategyParticipantState.Stopped) + legacyActors;
        var missingMembers = Roster.Where(member => participants.All(p => p.RosterIndex != member.Index)).ToList();

        if (occupied + missingMembers.Count > FictionalExpansionOptions.ActorCap)
            return await GetStatusCoreAsync($"Deferred roster admission: {legacyActors} legacy actor(s) and " +
                $"{participants.Count(p => p.State != StrategyParticipantState.Stopped)} expansion reservation(s) use the five-actor cap.");

        foreach (var member in missingMembers)
        {
            var user = new User
            {
                FullName = member.Name,
                Email = member.Email,
                PasswordHash = BCrypt.Net.BCrypt.HashPassword(Guid.NewGuid().ToString("N")),
                Role = UserRole.Investor,
                IsBot = true,
                BotStyle = "FictionalExpansion",
                WalletBalance = 0m,
                JoinedAt = BusinessClock.UtcNow
            };
            _db.Users.Add(user);
            await _db.SaveChangesAsync();
            var participant = new StrategyParticipant
            {
                UserId = user.Id,
                RosterIndex = member.Index,
                StrategyStyle = member.Style,
                State = StrategyParticipantState.PendingFunding,
                CreatedAt = BusinessClock.UtcNow,
                UpdatedAt = BusinessClock.UtcNow
            };
            _db.StrategyParticipants.Add(participant);
            participants.Add(participant);
        }
        await _db.SaveChangesAsync();

        if (participants.Count < Roster.Length)
            return await GetStatusCoreAsync("Pilot IPOs are open, but the complete five-actor applicant roster is deferred until slots are available.");

        foreach (var participant in participants.Where(p => p.State == StrategyParticipantState.PendingFunding))
        {
            var user = await _db.Users.SingleAsync(u => u.Id == participant.UserId);
            if (user.WalletBalance != 0m || await _db.LedgerEntries.AnyAsync(e => e.UserId == user.Id && e.Type == "WelcomeBonus"))
                throw new AppProblem("A zero-start expansion applicant has nonzero or bonus cash; provisioning stopped without topping up.", 409);

            var deposit = await _wallet.DepositAsync(user.Id, new DepositRequest(
                _options.FixtureFundingAmount, "BankTransfer", null, $"FEXP-FUND-{participant.RosterIndex}"));
            participant.FundingDepositId = deposit.Id;
            participant.State = StrategyParticipantState.ReadyToApply;
            participant.UpdatedAt = BusinessClock.UtcNow;
        }
        await _db.SaveChangesAsync();

        foreach (var participant in participants.Where(p => p.State == StrategyParticipantState.ReadyToApply))
        {
            foreach (var entry in TargetIpos(participant, pilotIpos))
            {
                var ipo = await _db.Ipos.SingleAsync(row => row.Id == entry.IpoId);
                if (ipo.Status != IpoStatus.Open) continue;
                if (await _db.IpoApplications.AnyAsync(a => a.IpoId == ipo.Id && a.UserId == participant.UserId)) continue;
                await _ipos.ApplyAsync(participant.UserId,
                    new ApplyIpoRequest(ipo.Id, _options.SharesRequestedPerApplication));
            }
        }

        foreach (var entry in pilotIpos)
        {
            var expectedApplicants = participants.Count(p => TargetIpos(p, pilotIpos).Any(target => target.IpoId == entry.IpoId));
            var appliedApplicants = await _db.IpoApplications.CountAsync(a => a.IpoId == entry.IpoId);
            var ipo = await _db.Ipos.SingleAsync(row => row.Id == entry.IpoId);
            if (ipo.Status == IpoStatus.Open && expectedApplicants > 0 && appliedApplicants == expectedApplicants)
                await _ipos.AllotAsync(ipo.Id);
        }

        var allAllotted = true;
        foreach (var entry in pilotIpos)
        {
            var ipo = await _db.Ipos.SingleAsync(row => row.Id == entry.IpoId);
            if (ipo.Status != IpoStatus.Allotted) allAllotted = false;
            if (ipo.Status == IpoStatus.Allotted && entry.StockId == null)
            {
                entry.StockId = await _db.Stocks.Where(stock => stock.Symbol == entry.Symbol)
                    .Select(stock => (int?)stock.Id).SingleOrDefaultAsync();
            }
        }
        if (allAllotted)
        {
            var expansionStockIds = pilotIpos.Where(entry => entry.StockId != null)
                .Select(entry => entry.StockId!.Value).ToList();
            foreach (var participant in participants.Where(p => p.State == StrategyParticipantState.ReadyToApply))
            {
                var hasShares = await _db.Holdings.AnyAsync(h => h.UserId == participant.UserId &&
                    expansionStockIds.Contains(h.StockId));
                participant.State = hasShares ? StrategyParticipantState.Active : StrategyParticipantState.Stopped;
                participant.UpdatedAt = BusinessClock.UtcNow;
            }
        }
        await _db.SaveChangesAsync();
        return await GetStatusCoreAsync("Fictional pilot provisioning reconciled successfully.");
    });

    /// <summary>Read-only monitoring for the pilot and global actor cap.</summary>
    public Task<FictionalExpansionStatus> GetStatusAsync() => GetStatusCoreAsync(
        _options.Enabled ? "Expansion is enabled; no new round has been requested." : "Expansion is disabled; no provisioning or trading ran.");

    /// <summary>Durably stop expansion activation and cancel only orders tagged to its participants.</summary>
    public Task<ExpansionDrainResult> StopAndDrainAsync() => _db.InTransactionAsync(async () =>
    {
        await _db.LockExpansionStrategyAsync();
        var control = await _db.ExpansionControls.FirstOrDefaultAsync(row => row.Id == 1);
        if (control == null)
        {
            control = new ExpansionControl { Id = 1 };
            _db.ExpansionControls.Add(control);
        }
        control.Stopped = true;
        control.StoppedAt = BusinessClock.UtcNow;
        control.Detail = "Stopped by the admin control; only expansion-owned strategy orders were drained.";

        var participants = await _db.StrategyParticipants.ToListAsync();
        var participantIds = participants.Select(p => p.Id).ToList();
        var openOrders = await _db.Orders
            .Where(o => o.StrategyParticipantId != null && participantIds.Contains(o.StrategyParticipantId.Value) &&
                        (o.Status == OrderStatus.Open || o.Status == OrderStatus.PartiallyFilled))
            .OrderBy(o => o.StockId).ThenBy(o => o.Id)
            .Select(o => new { o.Id, o.UserId })
            .ToListAsync();
        var cancelled = 0;
        var finished = 0;
        foreach (var order in openOrders)
        {
            try
            {
                await new TradingService(_db, new MarketService(_db)).CancelOrderAsync(order.UserId, order.Id);
                cancelled++;
            }
            catch (AppProblem problem) when (problem.Message.Contains("already finished", StringComparison.OrdinalIgnoreCase))
            {
                finished++;
            }
        }
        foreach (var participant in participants)
        {
            participant.State = StrategyParticipantState.Stopped;
            participant.UpdatedAt = BusinessClock.UtcNow;
        }
        await _db.SaveChangesAsync();
        var status = await GetStatusCoreAsync(control.Detail);
        return new ExpansionDrainResult(cancelled, finished, status);
    });

    private async Task<List<ExpansionIpo>> EnsurePilotIposAsync()
    {
        var entries = new List<ExpansionIpo>();
        foreach (var definition in PilotIpos)
        {
            var entry = await _db.ExpansionIpos.FirstOrDefaultAsync(row => row.Symbol == definition.Symbol);
            if (entry == null)
            {
                if (await _db.Stocks.AnyAsync(stock => stock.Symbol == definition.Symbol) ||
                    await _db.Ipos.AnyAsync(ipo => ipo.Symbol == definition.Symbol))
                    throw new AppProblem($"Reserved fictional pilot identity {definition.Symbol} already exists outside the expansion registry; no existing record was changed.", 409);

                var company = await CreatePilotAccountAsync(definition.CompanyName, definition.CompanyEmail, UserRole.Company);
                var submitted = await _ipos.SubmitAsync(company.Id, new SubmitIpoRequest(
                    definition.CompanyName, definition.Symbol, definition.Sector,
                    "Fictional rehearsal issuer; no real company or investment is represented.",
                    _options.OfferSharesPerIpo, definition.Price, BusinessClock.UtcNow.Date,
                    definition.CompanyEmail, "000-000-0000"));
                entry = new ExpansionIpo { IpoId = submitted.Id, Symbol = definition.Symbol, CreatedAt = BusinessClock.UtcNow };
                _db.ExpansionIpos.Add(entry);
                await _db.SaveChangesAsync();
            }

            var ipo = await _db.Ipos.SingleAsync(row => row.Id == entry.IpoId);
            if (ipo.Status == IpoStatus.Submitted)
            {
                await _ipos.ApproveAsync(ipo.Id, new ReviewIpoRequest(
                    definition.CompanyName, definition.Symbol, definition.Sector,
                    "Fictional rehearsal issuer; no real company or investment is represented.",
                    _options.OfferSharesPerIpo, definition.Price, BusinessClock.UtcNow.Date));
            }
            else if (ipo.Status == IpoStatus.Upcoming)
            {
                await _ipos.ReleaseAsync(ipo.Id);
            }
            else if (ipo.Status is not (IpoStatus.Open or IpoStatus.Allotted))
            {
                throw new AppProblem($"Reserved fictional pilot IPO {definition.Symbol} is in unexpected state {ipo.Status}.", 409);
            }

            if (ipo.Status == IpoStatus.Allotted && entry.StockId == null)
                entry.StockId = await _db.Stocks.Where(stock => stock.Symbol == definition.Symbol)
                    .Select(stock => (int?)stock.Id).SingleOrDefaultAsync();
            entries.Add(entry);
        }
        await _db.SaveChangesAsync();
        return entries;
    }

    private async Task<User> CreatePilotAccountAsync(string name, string email, UserRole role)
    {
        var existing = await _db.Users.SingleOrDefaultAsync(user => user.Email == email);
        if (existing != null)
            throw new AppProblem($"Reserved fictional pilot account {email} already exists without the expansion registry; no existing user was changed.", 409);

        var user = new User
        {
            FullName = name,
            Email = email,
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(Guid.NewGuid().ToString("N")),
            Role = role,
            WalletBalance = 0m,
            JoinedAt = BusinessClock.UtcNow
        };
        _db.Users.Add(user);
        await _db.SaveChangesAsync();
        return user;
    }

    private static IEnumerable<ExpansionIpo> TargetIpos(StrategyParticipant participant, IReadOnlyList<ExpansionIpo> entries)
    {
        if (participant.RosterIndex == 0) return entries;
        if (participant.RosterIndex is 1 or 2) return entries.Take(1);
        if (participant.RosterIndex is 3 or 4) return entries.Skip(1).Take(1);
        return Array.Empty<ExpansionIpo>();
    }

    private async Task<int> CountLegacyActorsWithOpenOrdersAsync()
    {
        var userIds = await _db.Orders
            .Where(order => order.Status == OrderStatus.Open || order.Status == OrderStatus.PartiallyFilled)
            .Select(order => order.UserId).Distinct().ToListAsync();
        if (userIds.Count == 0) return 0;
        return await _db.Users.Where(user => userIds.Contains(user.Id) && user.IsBot &&
            !_db.StrategyParticipants.Any(participant => participant.UserId == user.Id)).CountAsync();
    }

    private async Task<FictionalExpansionStatus> GetStatusCoreAsync(string detail)
    {
        var stopped = await _db.ExpansionControls.Where(row => row.Id == 1).Select(row => (bool?)row.Stopped).SingleOrDefaultAsync() ?? false;
        var participants = await _db.StrategyParticipants.AsNoTracking().ToListAsync();
        var reserved = participants.Count(p => p.State != StrategyParticipantState.Stopped);
        var active = participants.Count(p => p.State == StrategyParticipantState.Active);
        var waiting = participants.Count(p => p.State is StrategyParticipantState.PendingFunding or StrategyParticipantState.ReadyToApply);
        var openOrders = await _db.Orders.CountAsync(order => order.StrategyParticipantId != null &&
            (order.Status == OrderStatus.Open || order.Status == OrderStatus.PartiallyFilled));
        return new FictionalExpansionStatus(_options.Enabled, stopped,
            await CountLegacyActorsWithOpenOrdersAsync(), reserved, active, waiting, openOrders, detail);
    }
}
