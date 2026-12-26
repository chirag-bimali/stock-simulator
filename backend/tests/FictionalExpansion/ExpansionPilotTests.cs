using Microsoft.EntityFrameworkCore;
using StockExchange.Application;
using StockExchange.Application.Contracts;
using StockExchange.Application.Services;
using StockExchange.Domain;
using StockExchange.Domain.Entities;
using StockExchange.Domain.Enums;
using StockExchange.Infrastructure;

internal static class ExpansionPilotTests
{
    internal static async Task RunAsync(DbContextOptions<AppDbContext> options)
    {
        var beforeUsers = 0;
        await using (var disabledDb = new AppDbContext(options))
        {
            beforeUsers = await disabledDb.Users.CountAsync();
            var disabled = new FictionalExpansionService(disabledDb, new IpoService(disabledDb),
                new WalletService(disabledDb), new FictionalExpansionOptions());
            var result = await disabled.EnsureTestPilotAsync();
            if (result.Enabled || await disabledDb.ExpansionIpos.AnyAsync() ||
                await disabledDb.StrategyParticipants.AnyAsync() || await disabledDb.Users.CountAsync() != beforeUsers)
                throw new Exception("Expansion must be default-off and make no provisioning changes.");
        }
        Console.WriteLine("PASS: expansion defaults off without provisioning users or IPOs");

        int reservedStockId;
        int usersBeforeCollision;
        int iposBeforeCollision;
        await using (var collisionSeed = new AppDbContext(options))
        {
            usersBeforeCollision = await collisionSeed.Users.CountAsync();
            iposBeforeCollision = await collisionSeed.Ipos.CountAsync();
            var reserved = new Stock
            {
                Symbol = FictionalExpansionOptions.FirstSymbol,
                CompanyName = "Pre-existing reserved identity control",
                Sector = "Fixture",
                CurrentPrice = 77m,
                PreviousClose = 76m,
                TotalShares = 1,
                IsActive = true
            };
            collisionSeed.Stocks.Add(reserved);
            await collisionSeed.SaveChangesAsync();
            reservedStockId = reserved.Id;
        }
        await using (var collisionDb = new AppDbContext(options))
        {
            try
            {
                await new FictionalExpansionService(collisionDb, new IpoService(collisionDb),
                    new WalletService(collisionDb), new FictionalExpansionOptions { Enabled = true }).EnsureTestPilotAsync();
                throw new Exception("A pre-existing reserved pilot identity must block provisioning.");
            }
            catch (AppProblem problem) when (problem.StatusCode == 409) { }
        }
        await using (var verifyCollision = new AppDbContext(options))
        {
            var reserved = await verifyCollision.Stocks.SingleAsync(stock => stock.Id == reservedStockId);
            if (reserved.Symbol != FictionalExpansionOptions.FirstSymbol || reserved.CurrentPrice != 77m ||
                await verifyCollision.Users.CountAsync() != usersBeforeCollision ||
                await verifyCollision.Ipos.CountAsync() != iposBeforeCollision ||
                await verifyCollision.ExpansionIpos.AnyAsync())
                throw new Exception("Reserved pilot collision must leave existing identity and accounts unchanged.");
            verifyCollision.Stocks.Remove(reserved);
            await verifyCollision.SaveChangesAsync();
        }
        Console.WriteLine("PASS: reserved fictional IPO identity collisions fail without changing existing records");

        int legacyBotId;
        int oldStockId;
        int legacyOrderId;
        await using (var seed = new AppDbContext(options))
        {
            var legacy = new User
            {
                FullName = "Legacy cap-control bot",
                Email = "legacy-cap-control@fictional.invalid",
                Role = UserRole.Investor,
                IsBot = true,
                BotStyle = "MarketMaker",
                WalletBalance = 0m
            };
            var stock = new Stock
            {
                Symbol = "CAPOLD",
                CompanyName = "Old control stock",
                Sector = "Fixture",
                CurrentPrice = 10m,
                PreviousClose = 10m,
                TotalShares = 1_000,
                IsActive = true
            };
            seed.Users.Add(legacy);
            seed.Stocks.Add(stock);
            await seed.SaveChangesAsync();
            legacyBotId = legacy.Id;
            oldStockId = stock.Id;
            var order = new Order
            {
                UserId = legacy.Id,
                StockId = stock.Id,
                Side = OrderSide.Buy,
                Type = OrderType.Limit,
                Status = OrderStatus.Open,
                Quantity = 1,
                LimitPrice = 9m,
                ReservedCash = 9m
            };
            seed.Orders.Add(order);
            await seed.SaveChangesAsync();
            legacyOrderId = order.Id;
        }

        var config = new FictionalExpansionOptions { Enabled = true };
        await using (var capacityDb = new AppDbContext(options))
        {
            var expansion = new FictionalExpansionService(capacityDb, new IpoService(capacityDb),
                new WalletService(capacityDb), config);
            var deferred = await expansion.EnsureTestPilotAsync();
            if (!deferred.Detail.StartsWith("Deferred roster admission", StringComparison.Ordinal) ||
                deferred.LegacyActorsWithOpenOrders != 1 || deferred.ReservedExpansionActors != 0 ||
                await capacityDb.StrategyParticipants.AnyAsync() ||
                (await capacityDb.Orders.SingleAsync(order => order.Id == legacyOrderId)).Status != OrderStatus.Open)
                throw new Exception("A full legacy actor slot must defer expansion without changing its open order.");
        }
        Console.WriteLine("PASS: full actor cap defers admission and preserves the legacy open order");

        await using (var release = new AppDbContext(options))
            await new TradingService(release, new MarketService(release)).CancelOrderAsync(legacyBotId, legacyOrderId);

        await using (var provisioningDb = new AppDbContext(options))
        {
            var expansion = new FictionalExpansionService(provisioningDb, new IpoService(provisioningDb),
                new WalletService(provisioningDb), config);
            var status = await expansion.EnsureTestPilotAsync();
            if (status.ActiveParticipants != 5 || status.ReservedExpansionActors != 5 || status.OpenStrategyOrders != 0)
                throw new Exception($"Expected five allotted expansion applicants without premature orders; status={status}.");
        }

        var beforeRetry = await ReadPilotSnapshot(options, oldStockId);
        await using (var restartDb = new AppDbContext(options))
        {
            var restarted = new FictionalExpansionService(restartDb, new IpoService(restartDb),
                new WalletService(restartDb), config);
            await restarted.EnsureTestPilotAsync();
        }
        var afterRetry = await ReadPilotSnapshot(options, oldStockId);
        if (beforeRetry != afterRetry)
            throw new Exception($"Pilot restart duplicated accounts, deposits, applications, or listings: before={beforeRetry}, after={afterRetry}.");
        Console.WriteLine("PASS: two IPOs use zero-start accounts, mock bank deposits, exact allotment, and idempotent restart");

        int firstStockId;
        int makerId;
        int momentumId;
        int momentumParticipantId;
        long startingPricePoints;
        await using (var makerDb = new AppDbContext(options))
        {
            firstStockId = await makerDb.Stocks.Where(stock => stock.Symbol == FictionalExpansionOptions.FirstSymbol)
                .Select(stock => stock.Id).SingleAsync();
            makerId = await makerDb.StrategyParticipants.Where(participant => participant.StrategyStyle == "MarketMaker")
                .Select(participant => participant.Id).SingleAsync();
            var momentum = await makerDb.StrategyParticipants.Where(participant => participant.RosterIndex == 1)
                .Select(participant => new { participant.Id, participant.UserId }).SingleAsync();
            momentumId = momentum.UserId;
            momentumParticipantId = momentum.Id;
            startingPricePoints = await makerDb.PricePoints.CountAsync(point => point.StockId == firstStockId);
        }

        var firstRound = await RunRound(options, config);
        if (!firstRound.Ran || firstRound.ParticipantsVisited != 1 || firstRound.OrdersPlaced != 4 || firstRound.TradesExecuted != 0)
            throw new Exception($"First fair round must place four retained quotes and no trades: {firstRound}.");
        long askOrderId;
        decimal askPrice;
        await using (var verifyQuotes = new AppDbContext(options))
        {
            var quotes = await verifyQuotes.Orders.Where(order => order.StrategyParticipantId == makerId &&
                (order.Status == OrderStatus.Open || order.Status == OrderStatus.PartiallyFilled)).ToListAsync();
            var firstBid = quotes.Single(order => order.StockId == firstStockId && order.Side == OrderSide.Buy);
            var firstAsk = quotes.Single(order => order.StockId == firstStockId && order.Side == OrderSide.Sell);
            if (firstBid.LimitPrice >= firstAsk.LimitPrice || quotes.Count != 4 ||
                await verifyQuotes.Trades.CountAsync(trade => trade.StockId == firstStockId) != 0 ||
                await verifyQuotes.PricePoints.CountAsync(point => point.StockId == firstStockId) != startingPricePoints ||
                (await verifyQuotes.Stocks.SingleAsync(stock => stock.Id == firstStockId)).CurrentPrice != 10m)
                throw new Exception("Maker-only quotes must remain separated and create no fill or price point.");
            askOrderId = firstAsk.Id;
            askPrice = firstAsk.LimitPrice;
        }

        await using (var postOnlyDb = new AppDbContext(options))
        {
            try
            {
                await new TradingService(postOnlyDb, new MarketService(postOnlyDb)).PlaceStrategyOrderAsync(
                    momentumId, momentumParticipantId,
                    new PlaceOrderRequest(firstStockId, "Buy", "Limit", 1, askPrice), postOnly: true);
                throw new Exception("A crossing post-only order must be rejected under the book lock.");
            }
            catch (AppProblem problem) when (problem.StatusCode == 409) { }
        }
        await using (var afterPostOnly = new AppDbContext(options))
        {
            if (await afterPostOnly.Trades.CountAsync(trade => trade.StockId == firstStockId) != 0 ||
                await afterPostOnly.Orders.CountAsync(order => order.StrategyParticipantId != null) != 4 ||
                (await afterPostOnly.Orders.SingleAsync(order => order.Id == askOrderId)).Status != OrderStatus.Open)
                throw new Exception("Rejected post-only orders must not trade or alter healthy resting quotes.");
        }
        Console.WriteLine("PASS: post-only lock preserves healthy separated quotes without synthetic fills");

        var rounds = new List<ExpansionRoundResult> { firstRound };
        for (var index = 0; index < 4; index++) rounds.Add(await RunRound(options, config));
        if (rounds.Skip(1).Any(round => !round.Ran || round.ParticipantsVisited != 1 || round.TradesExecuted != 1))
            throw new Exception("Independent directional actors should each execute through one genuine match.");
        await using (var tradesDb = new AppDbContext(options))
        {
            var expansionStockIds = await tradesDb.ExpansionIpos.Where(entry => entry.StockId != null)
                .Select(entry => entry.StockId!.Value).ToListAsync();
            var trades = await tradesDb.Trades.Where(trade => expansionStockIds.Contains(trade.StockId)).ToListAsync();
            var makerUserId = await tradesDb.StrategyParticipants.Where(participant => participant.Id == makerId)
                .Select(participant => participant.UserId).SingleAsync();
            var directionalUserIds = await tradesDb.StrategyParticipants.Where(participant => participant.Id != makerId)
                .Select(participant => participant.UserId).ToListAsync();
            var participatingDirectionals = trades.SelectMany(trade => new[] { trade.BuyerId, trade.SellerId })
                .Where(userId => directionalUserIds.Contains(userId)).Distinct().Count();
            if (trades.Count != 4 || participatingDirectionals != 4 ||
                !trades.Any(trade => trade.BuyerId == makerUserId) || !trades.Any(trade => trade.SellerId == makerUserId) ||
                await tradesDb.PricePoints.CountAsync(point => expansionStockIds.Contains(point.StockId)) != 4 ||
                await tradesDb.Orders.CountAsync(order => order.StrategyParticipantId == makerId &&
                    (order.Status == OrderStatus.Open || order.Status == OrderStatus.PartiallyFilled)) != 4)
                throw new Exception("Independent directional actors must execute both buy and sell against retained maker quotes.");
            var scheduleTurns = await tradesDb.StrategyParticipants.Select(participant => participant.ScheduleTurn).ToListAsync();
            if (scheduleTurns.Count != 5 || scheduleTurns.Distinct().Count() != 5)
                throw new Exception("Scheduler turns must remain fair and durable across worker/context restarts.");
        }
        var retained = await RunRound(options, config);
        if (retained.OrdersPlaced != 0 || retained.TradesExecuted != 0)
            throw new Exception("A scheduler visit with healthy quotes must retain rather than cancel and repost them.");
        Console.WriteLine("PASS: fair serial directional traders use genuine matches and the maker retains its quotes");

        int legacyOrderIdAfterCap;
        await using (var legacyDb = new AppDbContext(options))
        {
            var placed = await new TradingService(legacyDb, new MarketService(legacyDb)).PlaceOrderAsync(
                legacyBotId, new PlaceOrderRequest(oldStockId, "Buy", "Limit", 1, 8m));
            legacyOrderIdAfterCap = placed.Order.Id;
        }
        var cappedRound = await RunRound(options, config);
        if (cappedRound.Ran)
            throw new Exception("An active legacy bot must consume its slot without evicting expansion or legacy orders.");

        ExpansionDrainResult drain;
        await using (var stopDb = new AppDbContext(options))
        {
            var expansion = new FictionalExpansionService(stopDb, new IpoService(stopDb),
                new WalletService(stopDb), config);
            drain = await expansion.StopAndDrainAsync();
        }
        await using (var finalDb = new AppDbContext(options))
        {
            if (!drain.Status.Stopped || drain.CancelledOrders != 4 || drain.Status.OpenStrategyOrders != 0 ||
                (await finalDb.Orders.SingleAsync(order => order.Id == legacyOrderIdAfterCap)).Status != OrderStatus.Open ||
                await finalDb.StrategyParticipants.AnyAsync(participant => participant.State != StrategyParticipantState.Stopped))
                throw new Exception("Stop must drain only expansion-owned orders and leave the legacy order untouched.");
        }
        var stoppedRound = await RunRound(options, config);
        if (stoppedRound.Ran)
            throw new Exception("Durable stop control must prevent expansion strategy restart.");
        Console.WriteLine("PASS: five-actor cap defers new work and stop drains only expansion orders");
    }

    private static async Task<ExpansionRoundResult> RunRound(DbContextOptions<AppDbContext> options,
        FictionalExpansionOptions config)
    {
        await using var db = new AppDbContext(options);
        return await new ExpansionStrategyTrader(db, new TradingService(db, new MarketService(db)), config).RunRoundAsync();
    }

    private static async Task<(int Users, int Deposits, int Applications, int Stocks, int Ipos, decimal BankFunding)> ReadPilotSnapshot(
        DbContextOptions<AppDbContext> options, int oldStockId)
    {
        await using var db = new AppDbContext(options);
        var ids = await db.StrategyParticipants.Select(participant => participant.UserId).ToListAsync();
        var entries = await db.ExpansionIpos.ToListAsync();
        var stockIds = await db.Stocks.Where(stock => entries.Select(entry => entry.Symbol).Contains(stock.Symbol))
            .Select(stock => stock.Id).ToListAsync();
        var bankDeposits = await db.Deposits.Where(deposit => ids.Contains(deposit.UserId) &&
            deposit.Method == PaymentMethod.BankTransfer).ToListAsync();
        var bankFunding = bankDeposits.Sum(deposit => deposit.Amount);
        var usersAreZeroStartBots = await db.Users.Where(user => ids.Contains(user.Id))
            .AllAsync(user => user.IsBot && user.WalletBalance >= 0m);
        var welcomeBonus = await db.LedgerEntries.AnyAsync(entry => ids.Contains(entry.UserId) && entry.Type == "WelcomeBonus");
        var unexpectedLegacyHoldings = await db.Holdings.AnyAsync(holding => stockIds.Contains(holding.StockId) &&
            db.Users.Any(user => user.Id == holding.UserId && user.IsBot &&
                !db.StrategyParticipants.Any(participant => participant.UserId == user.Id)));
        var nonParticipantHoldings = await db.Holdings.AnyAsync(holding => stockIds.Contains(holding.StockId) &&
            !ids.Contains(holding.UserId));
        var oldStockExpansionHoldings = await db.Holdings.AnyAsync(holding => holding.StockId == oldStockId && ids.Contains(holding.UserId));
        var supplyByStock = await db.Holdings.Where(holding => stockIds.Contains(holding.StockId))
            .GroupBy(holding => holding.StockId).Select(group => new { StockId = group.Key, Shares = group.Sum(item => item.Quantity) })
            .ToDictionaryAsync(row => row.StockId, row => row.Shares);
        if (!usersAreZeroStartBots || welcomeBonus || bankDeposits.Count != ids.Count || unexpectedLegacyHoldings ||
            nonParticipantHoldings || oldStockExpansionHoldings || stockIds.Count != 2 ||
            stockIds.Any(stockId => !supplyByStock.TryGetValue(stockId, out var shares) || shares != 60))
            throw new Exception("Pilot accounts must be zero-start simulated investors; IPO shares must conserve supply and remain cohort-isolated.");
        return (await db.Users.CountAsync(user => ids.Contains(user.Id)), bankDeposits.Count,
            await db.IpoApplications.CountAsync(application => ids.Contains(application.UserId)),
            await db.Stocks.CountAsync(stock => entries.Select(entry => entry.Symbol).Contains(stock.Symbol)),
            await db.Ipos.CountAsync(ipo => entries.Select(entry => entry.IpoId).Contains(ipo.Id)), bankFunding);
    }
}
