using Microsoft.EntityFrameworkCore;
using Npgsql;
using StockExchange.Application;
using StockExchange.Application.Contracts;
using StockExchange.Application.Services;
using StockExchange.Domain;
using StockExchange.Domain.Entities;
using StockExchange.Domain.Enums;
using StockExchange.Infrastructure;

internal static class PromotionSafetyTests
{
    private sealed class CountingTokens : ITokenService
    {
        public int Created { get; private set; }
        public void Reset() => Created = 0;

        public string CreateToken(int userId, string email, string role)
        {
            Created++;
            return $"token-{userId}-{email}";
        }
    }

    private static DbContextOptions<AppDbContext> Options(string host, string db) =>
        new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(new NpgsqlConnectionStringBuilder
            {
                Host = host, Port = 5432, Database = db, Username = "promotion_test", Pooling = false
            }.ConnectionString).Options;

    private static async Task<AppDbContext> NewDbAsync(string host, string db)
    {
        var context = new AppDbContext(Options(host, db));
        await context.Database.EnsureCreatedAsync();
        return context;
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    private static async Task ExpectProblemAsync(Func<Task> action, int status, string messageContains, string scenario)
    {
        try
        {
            await action();
        }
        catch (AppProblem ex)
        {
            Check(ex.StatusCode == status, $"{scenario}: expected status {status}, got {ex.StatusCode} ({ex.Message})");
            if (messageContains.Length > 0)
                Check(ex.Message.Contains(messageContains, StringComparison.OrdinalIgnoreCase),
                    $"{scenario}: message '{ex.Message}' lacks '{messageContains}'");
            return;
        }
        throw new Exception($"{scenario}: expected AppProblem but call succeeded");
    }

    internal static async Task AuthRegistrationAndRoleProtectionAsync(string host)
    {
        await using var db = await NewDbAsync(host, "promotion_auth");
        var tokens = new CountingTokens();
        var accounts = new AccountService(db, tokens);
        var admin = new AdminService(db);

        // Direct C# policy checks: exact legacy issuer/officer plus investor suffix.
        Check(HgenPilotPolicy.IsReservedEmail("hgen.company@pilot.invalid"), "exact issuer email not detected");
        Check(HgenPilotPolicy.IsReservedEmail("hgen.officer@pilot.invalid"), "exact officer email not detected");
        Check(HgenPilotPolicy.IsReservedEmail(" HGEN.COMPANY@PILOT.INVALID "), "issuer email case/space not detected");
        Check(HgenPilotPolicy.IsReservedEmail("HGEN.OFFICER@PILOT.INVALID"), "officer email case not detected");
        Check(HgenPilotPolicy.IsReservedEmail("a@hgen.pilot.invalid"), "exact reserved suffix not detected");
        Check(HgenPilotPolicy.IsReservedEmail(" A@HGEN.PILOT.INVALID "), "case/space reserved suffix not detected");
        Check(!HgenPilotPolicy.IsReservedEmail("x@hgen.company@pilot.invalid"), "issuer-like suffix falsely reserved");
        Check(!HgenPilotPolicy.IsReservedEmail("x@hgen.officer@pilot.invalid"), "officer-like suffix falsely reserved");
        Check(!HgenPilotPolicy.IsReservedEmail("a@sub.hgen.pilot.invalid"), "subdomain falsely reserved");
        Check(!HgenPilotPolicy.IsReservedEmail("a@hgen.pilot.invalid.evil"), "suffix extension falsely reserved");
        Check(!HgenPilotPolicy.IsReservedEmail("a@not-hgen.pilot.invalid"), "non-exact suffix falsely reserved");

        var real = await accounts.RegisterAsync(new RegisterRequest("Real User", "real@example.test", "secret1", "Investor"));
        tokens.Reset();
        var realHash = (await db.Users.AsNoTracking().SingleAsync(u => u.Id == real.User.Id)).PasswordHash;

        var reserved = new User
        {
            FullName = "HGEN Investor 0001",
            Email = "investor0001@hgen.pilot.invalid",
            PasswordHash = realHash,
            Role = UserRole.Investor,
            IsBot = false,
            WalletBalance = 123456m,
            JoinedAt = new DateTime(2024, 1, 10, 6, 0, 0, DateTimeKind.Utc)
        };
        var reservedBrokenHash = new User
        {
            FullName = "HGEN Investor 0002",
            Email = "investor0002@hgen.pilot.invalid",
            PasswordHash = "not-a-bcrypt-hash",
            Role = UserRole.Investor,
            IsBot = false,
            WalletBalance = 0m,
            JoinedAt = new DateTime(2024, 1, 10, 6, 0, 0, DateTimeKind.Utc)
        };
        var company = new User
        {
            FullName = "HGEN Issuer",
            Email = "hgen.company@pilot.invalid",
            PasswordHash = realHash,
            Role = UserRole.Investor,
            IsBot = false,
            WalletBalance = 0m,
            JoinedAt = new DateTime(2023, 12, 19, 0, 1, 0, DateTimeKind.Utc)
        };
        var officer = new User
        {
            FullName = "HGEN Officer",
            Email = "hgen.officer@pilot.invalid",
            PasswordHash = "not-a-bcrypt-hash",
            Role = UserRole.Investor,
            IsBot = false,
            WalletBalance = 0m,
            JoinedAt = new DateTime(2023, 12, 19, 0, 2, 0, DateTimeKind.Utc)
        };
        db.Users.AddRange(reserved, reservedBrokenHash, company, officer);
        await db.SaveChangesAsync();

        // The HGEN issuer attribution points at an inert reserved investor account.
        db.Ipos.Add(new Ipo
        {
            CompanyUserId = company.Id,
            CompanyName = "Himalayan Green Energy",
            Symbol = "HGEN",
            Sector = "Energy",
            Description = "Pilot history",
            ContactEmail = company.Email,
            ContactPhone = "",
            TotalShares = 20000,
            SharesApplied = 0,
            PricePerShare = 100m,
            Status = IpoStatus.Allotted,
            ProposedOpenDate = new DateTime(2023, 12, 19, 0, 0, 0, DateTimeKind.Utc),
            OpenDate = new DateTime(2023, 12, 19, 0, 0, 0, DateTimeKind.Utc),
            SubmittedAt = new DateTime(2023, 12, 19, 0, 1, 0, DateTimeKind.Utc),
            ReviewedAt = new DateTime(2023, 12, 19, 0, 2, 0, DateTimeKind.Utc),
            OpenedAt = new DateTime(2023, 12, 19, 0, 2, 0, DateTimeKind.Utc),
            AllottedAt = new DateTime(2023, 12, 19, 0, 3, 0, DateTimeKind.Utc)
        });
        await db.SaveChangesAsync();

        // Reserved logins are rejected before password validation (malformed hash is never verified).
        foreach (var email in new[]
                 {
                     "investor0001@hgen.pilot.invalid", " INVESTOR0001@HGEN.PILOT.INVALID ",
                     "hgen.company@pilot.invalid", "HGEN.COMPANY@PILOT.INVALID",
                     "hgen.officer@pilot.invalid", "HGEN.OFFICER@PILOT.INVALID"
                 })
        {
            await ExpectProblemAsync(
                async () => { await accounts.LoginAsync(new LoginRequest(email, "secret1")); },
                401, "incorrect", "reserved login " + email);
        }
        await ExpectProblemAsync(
            async () => { await accounts.LoginAsync(new LoginRequest("investor0002@hgen.pilot.invalid", "secret1")); },
            401, "incorrect", "reserved login with malformed password hash");
        await ExpectProblemAsync(
            async () => { await accounts.LoginAsync(new LoginRequest("hgen.officer@pilot.invalid", "secret1")); },
            401, "incorrect", "officer login with malformed password hash");
        await ExpectProblemAsync(
            async () => { await accounts.LoginAsync(new LoginRequest("missing@hgen.pilot.invalid", "secret1")); },
            401, "incorrect", "reserved login missing user");
        Check(tokens.Created == 0, "reserved login issued a token");

        // Existing normal login behavior is unchanged.
        var login = await accounts.LoginAsync(new LoginRequest("real@example.test", "secret1"));
        Check(login.User.Id == real.User.Id && tokens.Created == 1, "normal login changed");
        tokens.Reset();
        await ExpectProblemAsync(
            async () => { await accounts.LoginAsync(new LoginRequest("real@example.test", "wrong-password")); },
            401, "incorrect", "normal wrong password changed");
        Check(tokens.Created == 0, "failed normal login issued a token");

        // Reserved registrations are blocked, including case/whitespace variants.
        foreach (var email in new[]
                 {
                     "new@hgen.pilot.invalid", "NEW@HGEN.PILOT.INVALID", " new@hgen.pilot.invalid ",
                     "hgen.company@pilot.invalid", "HGEN.COMPANY@PILOT.INVALID",
                     "hgen.officer@pilot.invalid", "HGEN.OFFICER@PILOT.INVALID"
                 })
        {
            await ExpectProblemAsync(
                async () => { await accounts.RegisterAsync(new RegisterRequest("Pilot", email, "secret1", "Investor")); },
                400, "reserved", "reserved registration " + email);
        }
        Check(!await db.Users.AnyAsync(u => u.Email == "new@hgen.pilot.invalid"), "reserved registration created a user");
        var similar = await accounts.RegisterAsync(new RegisterRequest("Similar A", "new@sub.hgen.pilot.invalid", "secret1", "Investor"));
        var similar2 = await accounts.RegisterAsync(new RegisterRequest("Similar B", "new@hgen.pilot.invalid.evil", "secret1", "Investor"));
        Check(similar.User.Email == "new@sub.hgen.pilot.invalid" && similar2.User.Email == "new@hgen.pilot.invalid.evil",
            "non-exact suffix registration changed");

        // Reserved accounts (including the issuer attribution) are inert Investor accounts.
        foreach (var user in new[] { reserved, reservedBrokenHash, company, officer })
        {
            await ExpectProblemAsync(
                async () => { await admin.ChangeUserRoleAsync(user.Id, new UpdateUserRoleRequest("Admin")); },
                400, "role", "reserved role change " + user.Email);
            await ExpectProblemAsync(
                async () => { await admin.ChangeUserRoleAsync(user.Id, new UpdateUserRoleRequest("Investor")); },
                400, "role", "reserved same-role change " + user.Email);
        }
        var roles = await db.Users.AsNoTracking()
            .Where(u => u.Id == reserved.Id || u.Id == reservedBrokenHash.Id ||
                        u.Id == company.Id || u.Id == officer.Id)
            .Select(u => u.Role).ToListAsync();
        Check(roles.All(r => r == UserRole.Investor), "reserved user role changed");

        var promoted = await admin.ChangeUserRoleAsync(real.User.Id, new UpdateUserRoleRequest("Officer"));
        Check(promoted.Role == "Officer" &&
              (await db.Users.AsNoTracking().SingleAsync(u => u.Id == real.User.Id)).Role == UserRole.Officer,
            "normal role change behavior changed");
    }

    internal static async Task PilotScopeRegistrationRegressionAsync(string host)
    {
        await using var db = await NewDbAsync(host, "promotion_pilot_scope");
        var tokens = new CountingTokens();
        var accounts = new AccountService(db, tokens);
        var admin = new AdminService(db);
        var pilotTime = new DateTime(2024, 1, 10, 6, 0, 0, DateTimeKind.Utc);
        var emails = new[]
        {
            "hgen.company@pilot.invalid", "hgen.officer@pilot.invalid", "investor0001@hgen.pilot.invalid"
        };

        // Public signup stays blocked for every reserved form.
        foreach (var email in emails)
        {
            await ExpectProblemAsync(
                async () => { await accounts.RegisterAsync(new RegisterRequest("Public", email, "secret1", "Investor")); },
                400, "reserved", "public reserved registration " + email);
        }
        Check(await db.Users.CountAsync() == 0, "public reserved registration created users");

        // Merely being inside a default BusinessClock scope is not pilot permission.
        using (BusinessClock.Enter(pilotTime))
        {
            await ExpectProblemAsync(
                async () => { await accounts.RegisterAsync(new RegisterRequest("Scoped", "investor0002@hgen.pilot.invalid", "secret1", "Investor")); },
                400, "reserved", "default-scope reserved registration");
        }

        // Isolated v3/v4 pilot runner scope (both opt-outs + cheap work factor) can register its accounts.
        using (BusinessClock.Enter(pilotTime, signupBonus: false, botHoldings: false, passwordWorkFactor: 4))
        {
            var company = await accounts.RegisterAsync(new RegisterRequest("HGEN Company", "hgen.company@pilot.invalid", "secret1", "Company"));
            var officer = await accounts.RegisterAsync(new RegisterRequest("HGEN Officer", "hgen.officer@pilot.invalid", "secret1", "Officer"));
            var investor = await accounts.RegisterAsync(new RegisterRequest("HGEN Investor 0001", "investor0001@hgen.pilot.invalid", "secret1", "Investor"));
            Check(company.User.Role == "Company" && officer.User.Role == "Officer" && investor.User.Role == "Investor",
                "pilot roles changed");
            Check(company.User.WalletBalance == 0m && officer.User.WalletBalance == 0m && investor.User.WalletBalance == 0m,
                "pilot registrations must start at zero");
            Check(company.User.JoinedAt == pilotTime && officer.User.JoinedAt == pilotTime && investor.User.JoinedAt == pilotTime,
                "pilot registration timestamp changed");
            tokens.Reset();

            // Login remains denied even inside the pilot scope.
            foreach (var email in emails)
            {
                await ExpectProblemAsync(
                    async () => { await accounts.LoginAsync(new LoginRequest(email, "secret1")); },
                    401, "incorrect", "pilot-scope login " + email);
            }
            Check(tokens.Created == 0, "pilot-scope login issued a token");

            // Reserved roles cannot be changed from inside the pilot scope either.
            await ExpectProblemAsync(
                async () => { await admin.ChangeUserRoleAsync(company.User.Id, new UpdateUserRoleRequest("Investor")); },
                400, "role", "pilot-scope company role change");
            await ExpectProblemAsync(
                async () => { await admin.ChangeUserRoleAsync(officer.User.Id, new UpdateUserRoleRequest("Investor")); },
                400, "role", "pilot-scope officer role change");
        }

        // Leaving the scope returns to public denial.
        await ExpectProblemAsync(
            async () => { await accounts.RegisterAsync(new RegisterRequest("Public", "investor0002@hgen.pilot.invalid", "secret1", "Investor")); },
            400, "reserved", "post-scope public reserved registration");
        foreach (var email in emails)
        {
            await ExpectProblemAsync(
                async () => { await accounts.LoginAsync(new LoginRequest(email, "secret1")); },
                401, "incorrect", "post-scope reserved login " + email);
        }
    }

    internal static async Task AdminAndLeaderboardExclusionsAsync(string host)
    {
        await using var db = await NewDbAsync(host, "promotion_admin");
        var today = DateTime.UtcNow.Date;
        var at = today.AddMinutes(1);

        var real1 = new User { Id = 1, FullName = "Real One", Email = "real1@example.test", Role = UserRole.Investor, WalletBalance = 1000m };
        var real2 = new User { Id = 2, FullName = "Real Two", Email = "real2@example.test", Role = UserRole.Investor, WalletBalance = 2000m };
        var pilot1 = new User { Id = 3, FullName = "Pilot One", Email = "investor0001@hgen.pilot.invalid", Role = UserRole.Investor, WalletBalance = 9_000_000m };
        var pilot2 = new User { Id = 4, FullName = "Pilot Two", Email = "investor0002@hgen.pilot.invalid", Role = UserRole.Investor, WalletBalance = 9_000_000m };
        var pilotUpper = new User { Id = 5, FullName = "Pilot Upper", Email = "PILOT.UPPER@HGEN.PILOT.INVALID", Role = UserRole.Investor, WalletBalance = 9_000_000m };
        var bot = new User { Id = 6, FullName = "Maker Bot", Email = "maker@bots.test", Role = UserRole.Investor, IsBot = true, WalletBalance = 500_000m };
        var pilotCompany = new User { Id = 7, FullName = "Pilot Company", Email = "hgen.company@pilot.invalid", Role = UserRole.Investor, WalletBalance = 9_000_000m };
        var pilotOfficer = new User { Id = 8, FullName = "Pilot Officer", Email = "HGEN.OFFICER@PILOT.INVALID", Role = UserRole.Investor, WalletBalance = 9_000_000m };
        db.Users.AddRange(real1, real2, pilot1, pilot2, pilotUpper, bot, pilotCompany, pilotOfficer);
        db.Stocks.AddRange(
            new Stock { Id = 1, Symbol = "HGEN", CompanyName = "Himalayan Green Energy", Sector = "Energy", CurrentPrice = 100m, PreviousClose = 100m, TotalShares = 20000, IsActive = true },
            new Stock { Id = 2, Symbol = "NHPC", CompanyName = "Nepal Hydro", Sector = "Energy", CurrentPrice = 200m, PreviousClose = 200m, TotalShares = 5000, IsActive = true });
        await db.SaveChangesAsync();

        Trade AddTrade(int id, int buyer, int seller, decimal value, DateTime when) => new()
        {
            Id = id, StockId = 1, BuyOrderId = id, SellOrderId = id, BuyerId = buyer, SellerId = seller,
            Quantity = 1, Price = value, TotalValue = value, TradedAt = when
        };
        db.Trades.AddRange(
            AddTrade(1, pilot1.Id, pilot2.Id, 100m, at),                 // simulation-only
            AddTrade(2, real1.Id, pilot1.Id, 200m, at.AddSeconds(1)),   // mixed
            AddTrade(3, pilot2.Id, real2.Id, 300m, at.AddSeconds(2)),   // mixed
            AddTrade(4, real1.Id, real2.Id, 400m, at.AddSeconds(3)),    // real
            AddTrade(5, pilotUpper.Id, pilot1.Id, 500m, at.AddSeconds(4)), // simulation-only (case)
            AddTrade(6, pilotCompany.Id, pilotOfficer.Id, 600m, at.AddSeconds(5)), // simulation-only (exact issuer/officer)
            AddTrade(7, real2.Id, pilotCompany.Id, 700m, at.AddSeconds(6))); // mixed with issuer

        Order AddOrder(int id, int userId, OrderStatus status, DateTime when) => new()
        {
            Id = id, UserId = userId, StockId = 1, Side = OrderSide.Buy, Type = OrderType.Limit,
            Status = status, Quantity = 10, FilledQuantity = status == OrderStatus.PartiallyFilled ? 4 : 0,
            LimitPrice = 100m, CreatedAt = when
        };
        db.Orders.AddRange(
            AddOrder(1, pilot1.Id, OrderStatus.Open, at),
            AddOrder(2, real1.Id, OrderStatus.Open, at.AddSeconds(1)),
            AddOrder(3, pilot2.Id, OrderStatus.PartiallyFilled, at.AddSeconds(2)),
            AddOrder(4, real2.Id, OrderStatus.Filled, at.AddSeconds(3)),
            AddOrder(5, pilotCompany.Id, OrderStatus.Open, at.AddSeconds(4)),
            AddOrder(6, pilotOfficer.Id, OrderStatus.PartiallyFilled, at.AddSeconds(5)));

        db.Holdings.AddRange(
            new Holding { UserId = pilot1.Id, StockId = 1, Quantity = 100000, AverageBuyPrice = 100m },
            new Holding { UserId = pilotCompany.Id, StockId = 1, Quantity = 100000, AverageBuyPrice = 100m },
            new Holding { UserId = pilotOfficer.Id, StockId = 1, Quantity = 100000, AverageBuyPrice = 100m },
            new Holding { UserId = real1.Id, StockId = 1, Quantity = 5, AverageBuyPrice = 100m });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        // Shared SQL filter must include exact legacy issuer/officer and investor suffix.
        var reservedSql = await HgenPilotPolicy.ReservedUsers(db.Users).Select(u => u.Email.ToLower()).ToListAsync();
        Check(reservedSql.OrderBy(e => e).SequenceEqual(new[]
            {
                "hgen.company@pilot.invalid", "hgen.officer@pilot.invalid", "investor0001@hgen.pilot.invalid",
                "investor0002@hgen.pilot.invalid", "pilot.upper@hgen.pilot.invalid"
            }.OrderBy(e => e)),
            "SQL reserved filter mismatch: " + string.Join(",", reservedSql.OrderBy(e => e)));
        var nonReservedSql = await HgenPilotPolicy.ExcludeReservedUsers(db.Users).Select(u => u.Email).ToListAsync();
        Check(nonReservedSql.OrderBy(e => e).SequenceEqual(new[] { "maker@bots.test", "real1@example.test", "real2@example.test" }),
            "SQL exclude filter mismatch: " + string.Join(",", nonReservedSql.OrderBy(e => e)));

        var admin = new AdminService(db);
        var stats = await admin.GetStatsAsync();
        Check(stats.TotalUsers == 2 && stats.TotalInvestors == 2,
            $"admin user counts include pilot/bot: {stats.TotalUsers}/{stats.TotalInvestors}");
        Check(stats.TradesToday == 4 && stats.OrdersToday == 4 && stats.TradedValueToday == 1600m,
            $"admin trade metrics wrong: {stats.TradesToday}/{stats.OrdersToday}/{stats.TradedValueToday}");
        Check(stats.PendingOrders == 1, $"admin pending orders wrong: {stats.PendingOrders}");
        Check(stats.TotalStocks == 2, "admin stock count changed");

        var users = await admin.GetUsersAsync();
        Check(users.Select(u => u.Id).SequenceEqual(new[] { 1, 2, 6 }),
            "admin users list wrong: " + string.Join(",", users.Select(u => u.Id)));

        var orders = await admin.GetAllOrdersAsync();
        Check(orders.Select(o => o.Id).OrderBy(x => x).SequenceEqual(new[] { 2, 4 }),
            "admin orders list wrong: " + string.Join(",", orders.Select(o => o.Id)));

        var trades = await admin.GetAllTradesAsync();
        Check(trades.Select(t => t.Id).OrderBy(x => x).SequenceEqual(new[] { 2, 3, 4, 7 }),
            "admin trades list wrong: " + string.Join(",", trades.Select(t => t.Id)));
        var mixed = trades.Single(t => t.Id == 2);
        Check(mixed.BuyerName == "Real One" && mixed.SellerName == "Pilot One", "mixed fill attribution lost");

        var leaderboard = await new PortfolioService(db).GetLeaderboardAsync();
        Check(leaderboard.Select(r => r.UserId).OrderBy(x => x).SequenceEqual(new[] { 1, 2 }),
            "leaderboard includes pilot/bot users: " + string.Join(",", leaderboard.Select(r => r.UserId)));
        Check(leaderboard.All(r => r.UserId != pilot1.Id && r.UserId != pilotUpper.Id &&
                                   r.UserId != pilotCompany.Id && r.UserId != pilotOfficer.Id),
            "reserved leaderboard rows present");
    }

    internal static async Task FilterBeforeLimitsAsync(string host)
    {
        await using var db = await NewDbAsync(host, "promotion_limits");
        var today = DateTime.UtcNow.Date;
        var baseTime = today.AddMinutes(1);
        var real = new User { Id = 1, FullName = "Real", Email = "real@example.test", Role = UserRole.Investor };
        var pilot = new User { Id = 2, FullName = "Pilot", Email = "investor0001@hgen.pilot.invalid", Role = UserRole.Investor };
        db.Users.AddRange(real, pilot);
        db.Stocks.Add(new Stock { Id = 1, Symbol = "HGEN", CompanyName = "Himalayan Green Energy", Sector = "Energy", CurrentPrice = 100m, PreviousClose = 100m, TotalShares = 20000, IsActive = true });
        db.Trades.Add(new Trade { Id = 1, StockId = 1, BuyOrderId = 1, SellOrderId = 1, BuyerId = real.Id, SellerId = real.Id, Quantity = 1, Price = 50m, TotalValue = 50m, TradedAt = baseTime });
        db.Orders.Add(new Order { Id = 1, UserId = real.Id, StockId = 1, Side = OrderSide.Buy, Type = OrderType.Limit, Status = OrderStatus.Open, Quantity = 1, LimitPrice = 50m, CreatedAt = baseTime });
        for (var i = 0; i < 205; i++)
        {
            var t = baseTime.AddSeconds(10 + i);
            db.Trades.Add(new Trade { Id = 100 + i, StockId = 1, BuyOrderId = 100 + i, SellOrderId = 100 + i, BuyerId = pilot.Id, SellerId = pilot.Id, Quantity = 1, Price = 100m, TotalValue = 100m, TradedAt = t });
            db.Orders.Add(new Order { Id = 100 + i, UserId = pilot.Id, StockId = 1, Side = OrderSide.Buy, Type = OrderType.Limit, Status = OrderStatus.Open, Quantity = 1, LimitPrice = 100m, CreatedAt = t });
        }
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var admin = new AdminService(db);
        var orders = await admin.GetAllOrdersAsync();
        Check(orders.Count == 1 && orders[0].Id == 1, $"admin orders limit applied before pilot filter: count={orders.Count}");
        var trades = await admin.GetAllTradesAsync();
        Check(trades.Count == 1 && trades[0].Id == 1, $"admin trades limit applied before pilot filter: count={trades.Count}");
        var stats = await admin.GetStatsAsync();
        Check(stats.PendingOrders == 1, $"pending order count wrong: {stats.PendingOrders}");
        Check(stats.TradesToday == 1 && stats.TradedValueToday == 50m,
            $"today metrics wrong: {stats.TradesToday}/{stats.TradedValueToday}");
    }

    internal static async Task BotExclusionAsync(string host)
    {
        await using var db = await NewDbAsync(host, "promotion_bot");
        var today = DateTime.UtcNow.Date;
        var yesterday = today.AddDays(-1);
        var reserved = new User { Id = 1, FullName = "Reserved Misflagged", Email = "reserved@hgen.pilot.invalid", Role = UserRole.Investor, IsBot = true, BotStyle = "MarketMaker", WalletBalance = 10_000_000m };
        var maker = new User { Id = 2, FullName = "Maker", Email = "maker@bots.test", Role = UserRole.Investor, IsBot = true, BotStyle = "MarketMaker", WalletBalance = 10_000_000m };
        var momentum = new User { Id = 3, FullName = "Momentum", Email = "momentum@bots.test", Role = UserRole.Investor, IsBot = true, BotStyle = "Momentum", WalletBalance = 10_000_000m };
        var contrarian = new User { Id = 4, FullName = "Contrarian", Email = "contrarian@bots.test", Role = UserRole.Investor, IsBot = true, BotStyle = "Contrarian", WalletBalance = 10_000_000m };
        var noise = new User { Id = 5, FullName = "Noise", Email = "noise@bots.test", Role = UserRole.Investor, IsBot = true, BotStyle = "Noise", WalletBalance = 10_000_000m };
        var hgen = new Stock { Id = 1, Symbol = "HGEN", CompanyName = "Himalayan Green Energy", Sector = "Energy", CurrentPrice = 150m, PreviousClose = 140m, TotalShares = 20000, IsActive = true, LastTickedDate = yesterday };
        var other = new Stock { Id = 2, Symbol = "NHPC", CompanyName = "Nepal Hydro", Sector = "Energy", CurrentPrice = 50m, PreviousClose = 50m, TotalShares = 5000, IsActive = true, LastTickedDate = yesterday };
        db.Users.AddRange(reserved, maker, momentum, contrarian, noise);
        db.Stocks.AddRange(hgen, other);
        await db.SaveChangesAsync();

        // Grants: HGEN never receives bot holdings; normal stocks still do.
        await BotHoldings.GiveBotsSharesAsync(db, hgen);
        Check(await db.Holdings.CountAsync(h => h.StockId == hgen.Id) == 0, "HGEN received bot holdings grant");
        await BotHoldings.GiveBotsSharesAsync(db, other);
        Check(await db.Holdings.CountAsync(h => h.StockId == other.Id) == 4, "normal bot holdings grant changed");
        Check(!await db.Holdings.AnyAsync(h => h.UserId == reserved.Id), "reserved misflagged user received bot holdings");

        // Give real bots HGEN shares too so a selection bug would let them trade it.
        foreach (var bot in new[] { maker, momentum, contrarian, noise })
            db.Holdings.Add(new Holding { UserId = bot.Id, StockId = hgen.Id, Quantity = 100, AverageBuyPrice = 140m });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var trading = new TradingService(db, new MarketService(db));
        await new BotTrader(db, trading).RunRoundAsync();

        await using var verify = new AppDbContext(Options(host, "promotion_bot"));
        var hgenRow = await verify.Stocks.AsNoTracking().SingleAsync(s => s.Id == hgen.Id);
        Check(hgenRow.CurrentPrice == 150m && hgenRow.PreviousClose == 150m && hgenRow.LastTickedDate == today,
            $"HGEN rollover wrong: price={hgenRow.CurrentPrice}, prev={hgenRow.PreviousClose}, ticked={hgenRow.LastTickedDate:o}");
        Check(await verify.Orders.CountAsync(o => o.StockId == hgen.Id) == 0, "bots placed HGEN orders");
        Check(await verify.Trades.CountAsync(t => t.StockId == hgen.Id) == 0, "bots traded HGEN");
        Check(await verify.PricePoints.CountAsync(p => p.StockId == hgen.Id) == 0, "bots created HGEN price points");
        Check(await verify.Holdings.Where(h => h.StockId == hgen.Id).SumAsync(h => h.Quantity) == 400, "HGEN holdings changed");

        var otherRow = await verify.Stocks.AsNoTracking().SingleAsync(s => s.Id == other.Id);
        Check(otherRow.LastTickedDate == today && otherRow.PreviousClose == 50m, "normal stock previous-close rollover changed");
        Check(await verify.Orders.AnyAsync(o => o.StockId == other.Id), "normal stock received no bot activity");
        Check(!await verify.Orders.AnyAsync(o => o.UserId == reserved.Id) &&
              !await verify.Trades.AnyAsync(t => t.BuyerId == reserved.Id || t.SellerId == reserved.Id),
            "reserved misflagged user was selected as a bot");
    }

    internal static async Task HgenRolloverNoBotsAsync(string host)
    {
        await using var db = await NewDbAsync(host, "promotion_rollover_nobots");
        var today = DateTime.UtcNow.Date;
        var yesterday = today.AddDays(-1);
        var hgen = new Stock { Id = 1, Symbol = "HGEN", CompanyName = "Himalayan Green Energy", Sector = "Energy", CurrentPrice = 150m, PreviousClose = 140m, TotalShares = 20000, IsActive = true, LastTickedDate = yesterday };
        var other = new Stock { Id = 2, Symbol = "NHPC", CompanyName = "Nepal Hydro", Sector = "Energy", CurrentPrice = 50m, PreviousClose = 40m, TotalShares = 5000, IsActive = true, LastTickedDate = yesterday };
        db.Stocks.AddRange(hgen, other);
        db.Trades.Add(new Trade { Id = 1, StockId = hgen.Id, BuyOrderId = 1, SellOrderId = 1, BuyerId = 1, SellerId = 2, Quantity = 10, Price = 150m, TotalValue = 1500m, TradedAt = yesterday.AddHours(6) });
        db.PricePoints.Add(new PricePoint { Id = 1, StockId = hgen.Id, Price = 150m, RecordedAt = yesterday.AddHours(6) });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        await new BotTrader(db, new TradingService(db, new MarketService(db))).RunRoundAsync();

        await using var verify = new AppDbContext(Options(host, "promotion_rollover_nobots"));
        var hgenRow = await verify.Stocks.AsNoTracking().SingleAsync(s => s.Id == hgen.Id);
        Check(hgenRow.CurrentPrice == 150m && hgenRow.PreviousClose == 150m && hgenRow.LastTickedDate == today,
            $"HGEN no-bot rollover wrong: price={hgenRow.CurrentPrice}, prev={hgenRow.PreviousClose}, ticked={hgenRow.LastTickedDate:o}");
        var otherRow = await verify.Stocks.AsNoTracking().SingleAsync(s => s.Id == other.Id);
        Check(otherRow.PreviousClose == 40m && otherRow.LastTickedDate == yesterday,
            "no-bot other listing rollover behavior changed");
        var trade = await verify.Trades.AsNoTracking().SingleAsync();
        Check(trade.Price == 150m && trade.Quantity == 10 && await verify.Trades.CountAsync() == 1,
            "imported HGEN trade prices changed");
        var point = await verify.PricePoints.AsNoTracking().SingleAsync();
        Check(point.Price == 150m && await verify.PricePoints.CountAsync() == 1,
            "HGEN history price points changed");
        Check(await verify.Orders.CountAsync() == 0, "no-bot round placed orders");
        Check(await verify.Holdings.CountAsync() == 0, "no-bot round granted holdings");

        // Already ticked today: preserve existing semantics (previous close untouched).
        var hgenSame = await verify.Stocks.SingleAsync(s => s.Id == hgen.Id);
        hgenSame.PreviousClose = 123m;
        await verify.SaveChangesAsync();
        await new BotTrader(verify, new TradingService(verify, new MarketService(verify))).RunRoundAsync();
        await using var verifyAgain = new AppDbContext(Options(host, "promotion_rollover_nobots"));
        var hgenAgain = await verifyAgain.Stocks.AsNoTracking().SingleAsync(s => s.Id == hgen.Id);
        Check(hgenAgain.PreviousClose == 123m && hgenAgain.CurrentPrice == 150m && hgenAgain.LastTickedDate == today,
            "already-ticked HGEN previous close changed");
    }

    internal static async Task HgenRolloverOnlyActiveListingAsync(string host)
    {
        await using var db = await NewDbAsync(host, "promotion_rollover_only");
        var today = DateTime.UtcNow.Date;
        var yesterday = today.AddDays(-1);
        var maker = new User { Id = 1, FullName = "Maker", Email = "maker@bots.test", Role = UserRole.Investor, IsBot = true, BotStyle = "MarketMaker", WalletBalance = 10_000_000m };
        var hgen = new Stock { Id = 1, Symbol = "HGEN", CompanyName = "Himalayan Green Energy", Sector = "Energy", CurrentPrice = 175m, PreviousClose = 160m, TotalShares = 20000, IsActive = true, LastTickedDate = yesterday };
        db.Users.Add(maker);
        db.Stocks.Add(hgen);
        await db.SaveChangesAsync();

        await BotHoldings.GiveBotsSharesAsync(db, hgen);
        Check(await db.Holdings.CountAsync() == 0, "HGEN-only listing received bot holdings grant");
        db.Holdings.Add(new Holding { UserId = maker.Id, StockId = hgen.Id, Quantity = 100, AverageBuyPrice = 160m });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        await new BotTrader(db, new TradingService(db, new MarketService(db))).RunRoundAsync();

        await using var verify = new AppDbContext(Options(host, "promotion_rollover_only"));
        var hgenRow = await verify.Stocks.AsNoTracking().SingleAsync(s => s.Id == hgen.Id);
        Check(hgenRow.CurrentPrice == 175m && hgenRow.PreviousClose == 175m && hgenRow.LastTickedDate == today,
            $"HGEN-only rollover wrong: price={hgenRow.CurrentPrice}, prev={hgenRow.PreviousClose}, ticked={hgenRow.LastTickedDate:o}");
        Check(await verify.Orders.CountAsync() == 0, "bots placed HGEN orders when it was the only active listing");
        Check(await verify.Trades.CountAsync() == 0, "bots traded HGEN when it was the only active listing");
        Check(await verify.PricePoints.CountAsync() == 0, "bots created HGEN price points");
        Check(await verify.Holdings.Where(h => h.StockId == hgen.Id).SumAsync(h => h.Quantity) == 100,
            "bots received HGEN grants or traded holdings");
    }

    internal static async Task NormalTradingMixedFillAndExecutedOnlyHistoryAsync(string host)
    {
        await using var db = await NewDbAsync(host, "promotion_trading");
        var fixedNow = DateTime.UtcNow.Date.AddHours(12);
        var buyer = new User { Id = 1, FullName = "Real Buyer", Email = "buyer@example.test", Role = UserRole.Investor, WalletBalance = 100_000m };
        var seller = new User { Id = 2, FullName = "HGEN Investor 0001", Email = "investor0001@hgen.pilot.invalid", Role = UserRole.Investor, IsBot = false, WalletBalance = 0m };
        var hgen = new Stock { Id = 1, Symbol = "HGEN", CompanyName = "Himalayan Green Energy", Sector = "Energy", CurrentPrice = 100m, PreviousClose = 100m, TotalShares = 20000, IsActive = true };
        db.Users.AddRange(buyer, seller);
        db.Stocks.Add(hgen);
        db.Holdings.Add(new Holding { UserId = seller.Id, StockId = hgen.Id, Quantity = 10, AverageBuyPrice = 100m });
        db.Orders.Add(new Order { UserId = seller.Id, StockId = hgen.Id, Side = OrderSide.Sell, Type = OrderType.Limit, Status = OrderStatus.Open, Quantity = 10, LimitPrice = 100m, CreatedAt = fixedNow.AddMinutes(-1) });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        using (BusinessClock.Enter(fixedNow, signupBonus: false, botHoldings: false))
        {
            var market = new MarketService(db);
            var trading = new TradingService(db, market);
            var placed = await trading.PlaceOrderAsync(buyer.Id, new PlaceOrderRequest(hgen.Id, "Buy", "Limit", 10, 100m));
            Check(placed.Order.Status == "Filled" && placed.Trades.Count == 1, "normal HGEN trading against mixed counterpart failed");

            await using var verify = new AppDbContext(Options(host, "promotion_trading"));
            var trade = await verify.Trades.AsNoTracking().SingleAsync();
            Check(trade.BuyerId == buyer.Id && trade.SellerId == seller.Id && trade.Quantity == 10 && trade.Price == 100m && trade.TotalValue == 1000m,
                "mixed fill settlement changed");
            var sellerRow = await verify.Users.AsNoTracking().SingleAsync(u => u.Id == seller.Id);
            var buyerRow = await verify.Users.AsNoTracking().SingleAsync(u => u.Id == buyer.Id);
            Check(sellerRow.WalletBalance == 1000m && buyerRow.WalletBalance == 99_000m, "mixed fill wallets wrong");
            var buyerHolding = await verify.Holdings.SingleAsync(h => h.UserId == buyer.Id && h.StockId == hgen.Id);
            Check(buyerHolding.Quantity == 10, "mixed fill buyer holding wrong");

            // Price points never create candles: HGEN history is executed-trade only.
            verify.PricePoints.Add(new PricePoint { StockId = hgen.Id, Price = 999m, RecordedAt = fixedNow.Date.AddDays(-1).AddHours(1) });
            await verify.SaveChangesAsync();
            var candles = await market.GetCandlesAsync(hgen.Id, 86400, 5);
            Check(candles.Count == 1 && candles[0].Volume == 10 && candles[0].Close == 100m && candles[0].Open == 100m,
                "HGEN executed-only daily candle wrong: " + string.Join(",", candles.Select(c => $"{c.StartedAt:o}:{c.Volume}@{c.Close}")));

            var admin = new AdminService(verify);
            var adminTrades = await admin.GetAllTradesAsync();
            Check(adminTrades.Count == 1 && adminTrades[0].BuyerName == "Real Buyer" && adminTrades[0].SellerName == "HGEN Investor 0001",
                "admin mixed fill lost");
            var adminOrders = await admin.GetAllOrdersAsync();
            Check(adminOrders.Count == 1 && adminOrders[0].Id == placed.Order.Id,
                "admin orders should keep real side and hide pilot side");
            var stats = await admin.GetStatsAsync();
            Check(stats.TradesToday == 1 && stats.TradedValueToday == 1000m && stats.PendingOrders == 0,
                $"mixed fill admin metrics wrong: {stats.TradesToday}/{stats.TradedValueToday}/{stats.PendingOrders}");
        }
    }

    internal static async Task Full679DeepDailyCandlesAsync(string host)
    {
        await using var db = await NewDbAsync(host, "promotion_candles");
        db.Users.AddRange(
            new User { Id = 1, FullName = "Buyer", Email = "buyer@example.test", Role = UserRole.Investor },
            new User { Id = 2, FullName = "Seller", Email = "seller@example.test", Role = UserRole.Investor });
        db.Stocks.Add(new Stock { Id = 1, Symbol = "HGEN", CompanyName = "Himalayan Green Energy", Sector = "Energy", CurrentPrice = 100m, PreviousClose = 100m, TotalShares = 20000, IsActive = true });
        await db.SaveChangesAsync();

        var start = new DateTime(2024, 1, 1, 6, 0, 0, DateTimeKind.Utc);
        var end = new DateTime(2026, 12, 18, 6, 0, 0, DateTimeKind.Utc);
        var totalDays = (end.Date - start.Date).Days;
        var tradeDates = new HashSet<DateTime>();
        var expected = new List<(DateTime Day, decimal Price, long Volume)>();
        for (var i = 0; i < 679; i++)
        {
            var day = start.AddDays((int)((long)i * totalDays / 678));
            tradeDates.Add(day.Date);
            var price = 100m + (i % 37) * 0.5m;
            var qty = 10L + (i % 5);
            expected.Add((day.Date, price, qty));
            db.Trades.Add(new Trade
            {
                StockId = 1, BuyOrderId = i + 1, SellOrderId = i + 1, BuyerId = 1, SellerId = 2,
                Quantity = qty, Price = price, TotalValue = price * qty, TradedAt = day
            });
        }
        var syntheticDays = new List<DateTime>();
        for (var d = start.Date; syntheticDays.Count < 5 && d <= end.Date; d = d.AddDays(1))
            if (!tradeDates.Contains(d)) syntheticDays.Add(d);
        foreach (var d in syntheticDays)
            db.PricePoints.Add(new PricePoint { StockId = 1, Price = 999m, RecordedAt = d.AddHours(1) });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var market = new MarketService(db);
        var clock = new DateTime(2026, 12, 19, 0, 0, 0, DateTimeKind.Utc);
        using (BusinessClock.Enter(clock, signupBonus: false, botHoldings: false))
        {
            var candles = await market.GetCandlesAsync(1, 86400, 1200, deep: true);
            Check(candles.Count == 679, $"expected 679 deep daily HGEN candles, got {candles.Count}");
            Check(candles.Select(c => c.StartedAt).SequenceEqual(expected.Select(e => e.Day)),
                "deep daily candle buckets differ from executed trade days");
            for (var i = 0; i < expected.Count; i++)
            {
                var c = candles[i];
                var e = expected[i];
                Check(c.StartedAt.Kind == DateTimeKind.Utc && c.Open == e.Price && c.High == e.Price && c.Low == e.Price &&
                      c.Close == e.Price && c.Volume == e.Volume,
                    $"deep daily candle {i} OHLCV mismatch");
            }
            Check(!candles.Any(c => c.Close == 999m), "synthetic price point became an executed candle");
            var subset = await market.GetCandlesAsync(1, 86400, 679, deep: true);
            Check(subset.Count > 0 && subset.Count <= 679, "deep count 679 not accepted");
            try
            {
                await market.GetCandlesAsync(1, 86400, 679, deep: false);
                throw new Exception("legacy candle cap changed");
            }
            catch (AppProblem ex) when (ex.StatusCode == 400)
            {
            }
        }
    }

    internal static async Task PriceHistoryDeterministicTiesAsync(string host)
    {
        await using var db = await NewDbAsync(host, "promotion_history");
        db.Stocks.Add(new Stock
        {
            Id = 1, Symbol = "HGEN", CompanyName = "Himalayan Green Energy", Sector = "Energy",
            CurrentPrice = 181734.29m, PreviousClose = 181734.29m, TotalShares = 20000, IsActive = true
        });
        await db.SaveChangesAsync();

        var cutoffTie = new DateTime(2026, 12, 18, 8, 53, 0, DateTimeKind.Utc);
        var lastTie = new DateTime(2026, 12, 18, 8, 54, 15, DateTimeKind.Utc);
        var points = new List<PricePoint>();

        // 15 points share the cutoff timestamp: newest 60 must keep the highest Ids (3..15).
        for (var i = 0; i < 15; i++)
            points.Add(new PricePoint { StockId = 1, Price = 100m + i, RecordedAt = cutoffTie });

        // 45 distinct newer timestamps between the cutoff tie and the final tie.
        for (var i = 0; i < 45; i++)
            points.Add(new PricePoint { StockId = 1, Price = 200m + i, RecordedAt = cutoffTie.AddSeconds(i + 1) });

        // Last timestamp is tied: higher Id (181734.29) must be selected and ordered last.
        points.Add(new PricePoint { StockId = 1, Price = 179627.56m, RecordedAt = lastTie });
        points.Add(new PricePoint { StockId = 1, Price = 181734.29m, RecordedAt = lastTie });

        db.PricePoints.AddRange(points);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var history = await new MarketService(db).GetPriceHistoryAsync(1);
        Check(history.Count == 60, $"expected 60 recent price points, got {history.Count}");

        var expected = new List<(decimal Price, DateTime At)>();
        for (var i = 2; i < 15; i++)
            expected.Add((100m + i, cutoffTie));
        for (var i = 0; i < 45; i++)
            expected.Add((200m + i, cutoffTie.AddSeconds(i + 1)));
        expected.Add((179627.56m, lastTie));
        expected.Add((181734.29m, lastTie));

        for (var i = 0; i < expected.Count; i++)
        {
            Check(history[i].Price == expected[i].Price && history[i].RecordedAt == expected[i].At,
                $"history point {i} mismatch: got {history[i].Price}@{history[i].RecordedAt:o}, " +
                $"expected {expected[i].Price}@{expected[i].At:o}");
        }
        Check(history[^1].Price == 181734.29m && history[^1].RecordedAt == lastTie,
            $"last tied price point wrong: {history[^1].Price}@{history[^1].RecordedAt:o}");
    }
}
