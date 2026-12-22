using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using StockExchange.Domain.Entities;
using StockExchange.Domain.Enums;
using StockExchange.HgenPromotion;
using StockExchange.Infrastructure;

namespace HgenPromotionTests;

internal static class Fixture
{
    public static readonly DateTime T0 = new(2023, 12, 19, 0, 0, 0, DateTimeKind.Utc);
    public static readonly DateTime Trade1At = new(2024, 1, 1, 5, 0, 0, DateTimeKind.Utc);
    public static readonly DateTime Trade2At = new(2024, 1, 2, 5, 0, 0, DateTimeKind.Utc);
    public static readonly DateTime CutoffAt = new(2026, 12, 19, 0, 0, 0, DateTimeKind.Utc);

    public sealed record UserRow(int Id, string FullName, string Email, string PasswordHash, UserRole Role,
        bool IsBot, string BotStyle, decimal WalletBalance, DateTime JoinedAt);

    public sealed record AppRow(int Id, int IpoId, int UserId, long SharesRequested, long SharesAllotted,
        decimal AmountPaid, IpoApplicationStatus Status, DateTime AppliedAt);

    public sealed record DepositRow(int Id, int UserId, decimal Amount, PaymentMethod Method,
        DepositStatus Status, string ReferenceId, DateTime MadeAt);

    public sealed record OrderRow(int Id, int UserId, int StockId, OrderSide Side, OrderType Type,
        OrderStatus Status, long Quantity, decimal LimitPrice, long FilledQuantity, decimal FilledAmount,
        decimal ReservedCash, DateTime CreatedAt, DateTime? ClosedAt);

    public sealed record TradeRow(int Id, int StockId, int BuyOrderId, int SellOrderId, int BuyerId,
        int SellerId, long Quantity, decimal Price, decimal TotalValue, DateTime TradedAt);

    public sealed record HoldingRow(int Id, int UserId, int StockId, long Quantity, decimal AverageBuyPrice);

    public sealed record LedgerRow(int Id, int UserId, string Type, string Description, decimal Amount,
        decimal BalanceAfter, string ReferenceId, DateTime HappenedAt);

    public sealed record PricePointRow(int Id, int StockId, decimal Price, DateTime RecordedAt);

    public sealed record NewsRow(int Id, string Headline, DateTime CreatedAt);

    public sealed record WatchRow(int Id, int UserId, int StockId, DateTime AddedAt);

    public sealed record ActionRow(long Id, string ActionKey, string Stage, DateTime BusinessTimeUtc,
        string Kind, string DetailsJson, DateTime RecordedAtUtc);

    public static readonly UserRow[] Users =
    {
        new(1, "Himalayan Green Energy (Pilot Company)", "hgen.company@pilot.invalid",
            "$2a$04$SOURCE-HASH-company-000000000000000000000000000000000000000000000", UserRole.Company,
            false, "", 0m, T0.AddMinutes(1)),
        new(2, "HGEN Pilot Officer", "hgen.officer@pilot.invalid",
            "$2a$04$SOURCE-HASH-officer-000000000000000000000000000000000000000000000", UserRole.Officer,
            false, "", 0m, T0.AddMinutes(2)),
        new(3, "HGEN Investor 0001", "investor0001@hgen.pilot.invalid",
            "$2a$04$SOURCE-HASH-investor1-00000000000000000000000000000000000000000000", UserRole.Investor,
            false, "", 8290m, T0.AddMinutes(10)),
        new(4, "HGEN Investor 0002", "investor0002@hgen.pilot.invalid",
            "$2a$04$SOURCE-HASH-investor2-00000000000000000000000000000000000000000000", UserRole.Investor,
            false, "", 4710m, T0.AddMinutes(10).AddSeconds(15))
    };

    public static readonly AppRow[] Applications =
    {
        new(1, 1, 3, 14, 12, 1400m, IpoApplicationStatus.Allotted, T0.AddHours(7).AddSeconds(1)),
        new(2, 1, 4, 10, 8, 1000m, IpoApplicationStatus.Allotted, T0.AddHours(7).AddSeconds(2))
    };

    public static readonly DepositRow[] Deposits =
    {
        new(1, 3, 10000m, PaymentMethod.BankTransfer, DepositStatus.Completed,
            "DEP-20231219004000000-3", T0.AddMinutes(40)),
        new(2, 4, 5000m, PaymentMethod.BankTransfer, DepositStatus.Completed,
            "DEP-20231219004015000-4", T0.AddMinutes(40).AddSeconds(15))
    };

    public static readonly OrderRow[] Orders =
    {
        new(1, 3, 1, OrderSide.Buy, OrderType.Limit, OrderStatus.Filled, 4, 100m, 4, 400m, 0m,
            Trade1At, Trade1At),
        new(2, 4, 1, OrderSide.Sell, OrderType.Limit, OrderStatus.Filled, 4, 100m, 4, 400m, 0m,
            Trade1At, Trade1At),
        new(3, 3, 1, OrderSide.Buy, OrderType.Limit, OrderStatus.Filled, 1, 110m, 1, 110m, 0m,
            Trade2At, Trade2At),
        new(4, 4, 1, OrderSide.Sell, OrderType.Limit, OrderStatus.Filled, 1, 110m, 1, 110m, 0m,
            Trade2At, Trade2At),
        new(5, 3, 1, OrderSide.Sell, OrderType.Limit, OrderStatus.Cancelled, 2, 120m, 0, 0m, 0m,
            new DateTime(2024, 1, 2, 6, 0, 0, DateTimeKind.Utc),
            new DateTime(2024, 1, 2, 6, 30, 0, DateTimeKind.Utc))
    };

    public static readonly TradeRow[] Trades =
    {
        new(1, 1, 1, 2, 3, 4, 4, 100m, 400m, Trade1At),
        new(2, 1, 3, 4, 3, 4, 1, 110m, 110m, Trade2At)
    };

    public static readonly HoldingRow[] Holdings =
    {
        new(1, 3, 1, 17, 97.0588m),
        new(2, 4, 1, 3, 100.0000m)
    };

    public static readonly LedgerRow[] Ledger =
    {
        new(1, 3, "Deposit", "Added 10,000.00 via bank transfer", 10000m, 10000m,
            "DEP-20231219004000000-3", T0.AddMinutes(40)),
        new(2, 3, "IpoApplication", "Applied for 14 HGEN shares at 100.00", -1400m, 8600m,
            "IPO-HGEN-3", T0.AddHours(7).AddSeconds(1)),
        new(3, 3, "IpoRefund", "Refund for HGEN IPO application", 200m, 8800m,
            "IPO-REFUND-HGEN-3", T0.AddHours(8)),
        new(4, 3, "Buy", "Bought 4 HGEN at 100.00", -400m, 8400m, "TRD-HGEN-050000000", Trade1At),
        new(5, 3, "Buy", "Bought 1 HGEN at 110.00", -110m, 8290m, "TRD-HGEN-050000001", Trade2At),
        new(6, 4, "Deposit", "Added 5,000.00 via bank transfer", 5000m, 5000m,
            "DEP-20231219004015000-4", T0.AddMinutes(40).AddSeconds(15)),
        new(7, 4, "IpoApplication", "Applied for 10 HGEN shares at 100.00", -1000m, 4000m,
            "IPO-HGEN-4", T0.AddHours(7).AddSeconds(2)),
        new(8, 4, "IpoRefund", "Refund for HGEN IPO application", 200m, 4200m,
            "IPO-REFUND-HGEN-4", T0.AddHours(8)),
        new(9, 4, "Sell", "Sold 4 HGEN at 100.00", 400m, 4600m, "TRD-HGEN-050000000", Trade1At),
        new(10, 4, "Sell", "Sold 1 HGEN at 110.00", 110m, 4710m, "TRD-HGEN-050000001", Trade2At)
    };

    public static readonly PricePointRow[] PricePoints =
    {
        new(1, 1, 100m, Trade1At),
        new(2, 1, 110m, Trade2At)
    };

    public static readonly NewsRow[] News =
    {
        new(1, "HGEN fixture IPO opened.", T0.AddHours(6).AddMinutes(5)),
        new(2, "HGEN fixture listed.", T0.AddHours(8))
    };

    public static readonly WatchRow[] Watchlist =
    {
        new(1, 3, 1, new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc))
    };

    public static readonly ActionRow[] Actions =
    {
        new(1, "register:company", "registration", T0.AddMinutes(1), "register",
            "{\"role\":\"Company\",\"email\":\"hgen.company@pilot.invalid\",\"userId\":1,\"strategy\":null,\"investorIndex\":0}",
            T0.AddMinutes(1)),
        new(2, "register:officer", "registration", T0.AddMinutes(2), "register",
            "{\"role\":\"Officer\",\"email\":\"hgen.officer@pilot.invalid\",\"userId\":2,\"strategy\":null,\"investorIndex\":0}",
            T0.AddMinutes(2)),
        new(3, "finalize:complete", "finalize", new DateTime(2026, 12, 18, 9, 12, 3, DateTimeKind.Utc), "finalize",
            "{\"completed\":true}", new DateTime(2026, 12, 18, 9, 12, 3, DateTimeKind.Utc))
    };

    public static async Task SeedSourceAsync(string connectionString, bool includeOpenOrder = false,
        CancellationToken token = default)
    {
        await using var db = NewContext(connectionString);
        await db.Database.EnsureCreatedAsync(token);
        foreach (var u in Users)
        {
            db.Users.Add(new User
            {
                Id = u.Id, FullName = u.FullName, Email = u.Email, PasswordHash = u.PasswordHash,
                Role = u.Role, IsBot = u.IsBot, BotStyle = u.BotStyle, WalletBalance = u.WalletBalance,
                JoinedAt = u.JoinedAt
            });
        }
        db.Stocks.Add(new Stock
        {
            Id = 1, Symbol = "HGEN", CompanyName = "Himalayan Green Energy", Sector = "Energy",
            CurrentPrice = 110m, PreviousClose = 100m, TotalShares = 20, IsActive = true,
            ListedAt = T0.AddHours(8), LastTickedDate = new DateTime(2024, 1, 2, 0, 0, 0, DateTimeKind.Utc)
        });
        db.Ipos.Add(new Ipo
        {
            Id = 1, CompanyUserId = 1, CompanyName = "Himalayan Green Energy", Symbol = "HGEN",
            Sector = "Energy", Description = "Fixture pilot history", ContactEmail = "hgen.company@pilot.invalid",
            ContactPhone = "9800000000", TotalShares = 20, SharesApplied = 24, PricePerShare = 100m,
            Status = IpoStatus.Allotted, ProposedOpenDate = T0.AddHours(6), OpenDate = T0.AddHours(6),
            RejectionReason = "", SubmittedAt = T0.AddHours(6), ReviewedAt = T0.AddHours(6).AddMinutes(30),
            OpenedAt = T0.AddHours(7), AllottedAt = T0.AddHours(8)
        });
        await db.SaveChangesAsync(token);

        foreach (var a in Applications)
        {
            db.IpoApplications.Add(new IpoApplication
            {
                Id = a.Id, IpoId = a.IpoId, UserId = a.UserId, SharesRequested = a.SharesRequested,
                SharesAllotted = a.SharesAllotted, AmountPaid = a.AmountPaid, Status = a.Status,
                AppliedAt = a.AppliedAt
            });
        }
        foreach (var d in Deposits)
        {
            db.Deposits.Add(new Deposit
            {
                Id = d.Id, UserId = d.UserId, Amount = d.Amount, Method = d.Method, Status = d.Status,
                ReferenceId = d.ReferenceId, MadeAt = d.MadeAt
            });
        }
        foreach (var o in Orders)
        {
            db.Orders.Add(new Order
            {
                Id = o.Id, UserId = o.UserId, StockId = o.StockId, Side = o.Side, Type = o.Type,
                Status = o.Status, Quantity = o.Quantity, LimitPrice = o.LimitPrice,
                FilledQuantity = o.FilledQuantity, FilledAmount = o.FilledAmount,
                ReservedCash = o.ReservedCash, CreatedAt = o.CreatedAt, ClosedAt = o.ClosedAt
            });
        }
        if (includeOpenOrder)
        {
            db.Orders.Add(new Order
            {
                Id = 6, UserId = 3, StockId = 1, Side = OrderSide.Buy, Type = OrderType.Limit,
                Status = OrderStatus.Open, Quantity = 1, LimitPrice = 90m, CreatedAt = Trade2At.AddHours(2)
            });
        }
        foreach (var t in Trades)
        {
            db.Trades.Add(new Trade
            {
                Id = t.Id, StockId = t.StockId, BuyOrderId = t.BuyOrderId, SellOrderId = t.SellOrderId,
                BuyerId = t.BuyerId, SellerId = t.SellerId, Quantity = t.Quantity, Price = t.Price,
                TotalValue = t.TotalValue, TradedAt = t.TradedAt
            });
        }
        foreach (var h in Holdings)
        {
            db.Holdings.Add(new Holding
            {
                Id = h.Id, UserId = h.UserId, StockId = h.StockId, Quantity = h.Quantity,
                AverageBuyPrice = h.AverageBuyPrice
            });
        }
        foreach (var l in Ledger)
        {
            db.LedgerEntries.Add(new LedgerEntry
            {
                Id = l.Id, UserId = l.UserId, Type = l.Type, Description = l.Description,
                Amount = l.Amount, BalanceAfter = l.BalanceAfter, ReferenceId = l.ReferenceId,
                HappenedAt = l.HappenedAt
            });
        }
        foreach (var p in PricePoints)
        {
            db.PricePoints.Add(new PricePoint
            {
                Id = p.Id, StockId = p.StockId, Price = p.Price, RecordedAt = p.RecordedAt
            });
        }
        foreach (var n in News)
        {
            db.NewsItems.Add(new NewsItem { Id = n.Id, Headline = n.Headline, CreatedAt = n.CreatedAt });
        }
        foreach (var w in Watchlist)
        {
            db.WatchlistItems.Add(new WatchlistItem
            {
                Id = w.Id, UserId = w.UserId, StockId = w.StockId, AddedAt = w.AddedAt
            });
        }
        await db.SaveChangesAsync(token);

        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(token);
        await using (var ddl = new NpgsqlCommand("""
            CREATE TABLE IF NOT EXISTS hgen_lifecycle_checkpoint (
                name text PRIMARY KEY, plan_version text NOT NULL, plan_hash text NOT NULL,
                stage text NOT NULL, position bigint NOT NULL, business_time_utc timestamptz NOT NULL,
                committed_batches bigint NOT NULL DEFAULT 0, state jsonb NOT NULL, updated_at_utc timestamptz NOT NULL
            );
            CREATE TABLE IF NOT EXISTS hgen_lifecycle_actions (
                id bigserial PRIMARY KEY, action_key text NOT NULL UNIQUE, stage text NOT NULL,
                business_time_utc timestamptz NOT NULL, kind text NOT NULL, details jsonb NOT NULL,
                recorded_at_utc timestamptz NOT NULL
            );
            """, conn))
        {
            await ddl.ExecuteNonQueryAsync(token);
        }
        await using (var cp = new NpgsqlCommand("""
            INSERT INTO hgen_lifecycle_checkpoint
                (name, plan_version, plan_hash, stage, position, business_time_utc,
                 committed_batches, state, updated_at_utc)
            VALUES (@name, @pv, @ph, 'complete', 0, @bt, 3, '{}'::jsonb, @bt)
            """, conn))
        {
            cp.Parameters.AddWithValue("name", PromotionConstants.CheckpointName);
            cp.Parameters.AddWithValue("pv", PromotionConstants.PlanVersion);
            cp.Parameters.AddWithValue("ph", PromotionConstants.PlanHash);
            cp.Parameters.AddWithValue("bt", new DateTime(2026, 12, 18, 9, 12, 3, DateTimeKind.Utc));
            await cp.ExecuteNonQueryAsync(token);
        }
        foreach (var action in Actions)
        {
            await using var cmd = new NpgsqlCommand("""
                INSERT INTO hgen_lifecycle_actions
                    (id, action_key, stage, business_time_utc, kind, details, recorded_at_utc)
                VALUES (@id, @key, @stage, @bt, @kind, CAST(@details AS jsonb), @rec)
                """, conn);
            cmd.Parameters.AddWithValue("id", action.Id);
            cmd.Parameters.AddWithValue("key", action.ActionKey);
            cmd.Parameters.AddWithValue("stage", action.Stage);
            cmd.Parameters.AddWithValue("bt", action.BusinessTimeUtc);
            cmd.Parameters.AddWithValue("kind", action.Kind);
            cmd.Parameters.AddWithValue("details", action.DetailsJson);
            cmd.Parameters.AddWithValue("rec", action.RecordedAtUtc);
            await cmd.ExecuteNonQueryAsync(token);
        }
    }

    public static async Task SeedTargetBaselineAsync(string connectionString, string? collidingEmail = null,
        CancellationToken token = default)
    {
        await using var db = NewContext(connectionString);
        await db.Database.EnsureCreatedAsync(token);
        var t = new DateTime(2024, 1, 5, 5, 0, 0, DateTimeKind.Utc);
        db.Users.Add(new User
        {
            Id = 1, FullName = "System Admin", Email = "admin@exchange.test",
            PasswordHash = "baseline-admin-hash", Role = UserRole.Admin, IsBot = false,
            BotStyle = "", WalletBalance = 1500m, JoinedAt = t
        });
        if (collidingEmail != null)
        {
            db.Users.Add(new User
            {
                Id = 2, FullName = "Collision User", Email = collidingEmail,
                PasswordHash = "baseline-collision-hash", Role = UserRole.Investor, IsBot = false,
                BotStyle = "", WalletBalance = 0m, JoinedAt = t
            });
        }
        db.Stocks.Add(new Stock
        {
            Id = 1, Symbol = "NHPC", CompanyName = "Nepal Hydro Power", Sector = "Energy",
            CurrentPrice = 200m, PreviousClose = 195m, TotalShares = 5000, IsActive = true,
            ListedAt = t, LastTickedDate = t
        });
        db.Settings.AddRange(
            new Setting { Key = "Currency", Value = "NPR" },
            new Setting { Key = "CurrencySymbol", Value = "Rs." });
        db.NewsItems.Add(new NewsItem { Id = 1, Headline = "Existing live news", CreatedAt = t });
        db.Ipos.Add(new Ipo
        {
            Id = 1, CompanyUserId = 1, CompanyName = "Nepal Hydro Power", Symbol = "NHPC",
            Sector = "Energy", Description = "Existing baseline IPO", ContactEmail = "admin@exchange.test",
            ContactPhone = "", TotalShares = 5000, SharesApplied = 5000, PricePerShare = 100m,
            Status = IpoStatus.Allotted, ProposedOpenDate = t, OpenDate = t, RejectionReason = "",
            SubmittedAt = t, ReviewedAt = t, OpenedAt = t, AllottedAt = t
        });
        await db.SaveChangesAsync(token);

        db.Deposits.Add(new Deposit
        {
            Id = 1, UserId = 1, Amount = 500m, Method = PaymentMethod.BankTransfer,
            Status = DepositStatus.Completed, ReferenceId = "BASE-DEP-1", MadeAt = t
        });
        db.LedgerEntries.AddRange(
            new LedgerEntry
            {
                Id = 1, UserId = 1, Type = "WelcomeBonus", Description = "Starting virtual cash",
                Amount = 1000m, BalanceAfter = 1000m, ReferenceId = "BASE-WELCOME-1", HappenedAt = t
            },
            new LedgerEntry
            {
                Id = 2, UserId = 1, Type = "Deposit", Description = "Added 500.00 via bank transfer",
                Amount = 500m, BalanceAfter = 1500m, ReferenceId = "BASE-DEP-1", HappenedAt = t.AddMinutes(1)
            });
        db.Orders.Add(new Order
        {
            Id = 1, UserId = 1, StockId = 1, Side = OrderSide.Buy, Type = OrderType.Limit,
            Status = OrderStatus.Filled, Quantity = 2, LimitPrice = 200m, FilledQuantity = 2,
            FilledAmount = 400m, ReservedCash = 0m, CreatedAt = t, ClosedAt = t
        });
        db.Trades.Add(new Trade
        {
            Id = 1, StockId = 1, BuyOrderId = 1, SellOrderId = 1, BuyerId = 1, SellerId = 1,
            Quantity = 2, Price = 200m, TotalValue = 400m, TradedAt = t
        });
        db.Holdings.Add(new Holding
        {
            Id = 1, UserId = 1, StockId = 1, Quantity = 10, AverageBuyPrice = 195m
        });
        db.PricePoints.Add(new PricePoint { Id = 1, StockId = 1, Price = 200m, RecordedAt = t });
        db.WatchlistItems.Add(new WatchlistItem { Id = 1, UserId = 1, StockId = 1, AddedAt = t });
        await db.SaveChangesAsync(token);
    }

    public static AppDbContext NewContext(string connectionString)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connectionString).Options;
        return new AppDbContext(options);
    }

    public static async Task<string> WriteExportsAsync(string directory, CancellationToken token = default)
    {
        Directory.CreateDirectory(directory);
        var options = new JsonSerializerOptions { WriteIndented = true };

        var candles = new Dictionary<string, object?>
        {
            ["symbol"] = "HGEN",
            ["stockId"] = 1,
            ["intervalSeconds"] = 86400,
            ["deep"] = true,
            ["requestedCount"] = 1200,
            ["source"] = "MarketService.GetCandlesAsync",
            ["verificationClockUtc"] = CutoffAt.AddMinutes(-1),
            ["tradingStart"] = "2024-01-01",
            ["tradingEnd"] = "2024-01-02",
            ["inventedBars"] = false,
            ["count"] = 2,
            ["candles"] = new object[]
            {
                new Dictionary<string, object?>
                {
                    ["startedAt"] = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                    ["open"] = 100m, ["high"] = 100m, ["low"] = 100m, ["close"] = 100m, ["volume"] = 4
                },
                new Dictionary<string, object?>
                {
                    ["startedAt"] = new DateTime(2024, 1, 2, 0, 0, 0, DateTimeKind.Utc),
                    ["open"] = 110m, ["high"] = 110m, ["low"] = 110m, ["close"] = 110m, ["volume"] = 1
                }
            }
        };
        await WriteJsonAsync(Path.Combine(directory, "daily-candles.json"), candles, options, token);

        var trades = Trades.Select(t => new Dictionary<string, object?>
        {
            ["tradeId"] = t.Id, ["tradedAt"] = t.TradedAt, ["quantity"] = t.Quantity,
            ["price"] = t.Price, ["totalValue"] = t.TotalValue,
            ["buyOrderId"] = t.BuyOrderId, ["sellOrderId"] = t.SellOrderId,
            ["buyerId"] = t.BuyerId, ["buyerEmail"] = EmailOf(t.BuyerId),
            ["sellerId"] = t.SellerId, ["sellerEmail"] = EmailOf(t.SellerId)
        }).ToArray();
        await WriteJsonAsync(Path.Combine(directory, "trades.json"), trades, options, token);

        var ledger = Ledger.OrderBy(l => l.UserId).ThenBy(l => l.HappenedAt).ThenBy(l => l.Id)
            .Select(l => new Dictionary<string, object?>
            {
                ["userId"] = l.UserId, ["email"] = EmailOf(l.UserId), ["type"] = l.Type,
                ["description"] = l.Description, ["amount"] = l.Amount,
                ["balanceAfter"] = l.BalanceAfter, ["referenceId"] = l.ReferenceId,
                ["happenedAt"] = l.HappenedAt
            }).ToArray();
        await WriteJsonAsync(Path.Combine(directory, "investor-ledger.json"), ledger, options, token);

        var holdings = new Dictionary<string, object?>
        {
            ["symbol"] = "HGEN",
            ["totalShares"] = 20,
            ["holdings"] = Holdings.Select(h => new Dictionary<string, object?>
            {
                ["userId"] = h.UserId, ["email"] = EmailOf(h.UserId), ["stockId"] = h.StockId,
                ["symbol"] = "HGEN", ["quantity"] = h.Quantity, ["averageBuyPrice"] = h.AverageBuyPrice
            }).ToArray()
        };
        await WriteJsonAsync(Path.Combine(directory, "holdings.json"), holdings, options, token);

        var applications = Applications.OrderBy(a => EmailOf(a.UserId), StringComparer.Ordinal)
            .Select(a => new Dictionary<string, object?>
            {
                ["userId"] = a.UserId, ["email"] = EmailOf(a.UserId),
                ["sharesRequested"] = a.SharesRequested, ["sharesAllotted"] = a.SharesAllotted,
                ["amountPaid"] = a.AmountPaid,
                ["refundAmount"] = a.AmountPaid - a.SharesAllotted * 100m,
                ["status"] = a.Status.ToString(), ["appliedAt"] = a.AppliedAt
            }).ToArray();
        await WriteJsonAsync(Path.Combine(directory, "applications.json"), applications, options, token);

        var news = News.Select(n => new Dictionary<string, object?>
        {
            ["headline"] = n.Headline, ["createdAt"] = n.CreatedAt
        }).ToArray();
        await WriteJsonAsync(Path.Combine(directory, "news.json"), news, options, token);

        var actions = Actions.Select(a => new Dictionary<string, object?>
        {
            ["actionKey"] = a.ActionKey, ["stage"] = a.Stage, ["businessTimeUtc"] = a.BusinessTimeUtc,
            ["kind"] = a.Kind, ["details"] = JsonSerializer.Deserialize<JsonElement>(a.DetailsJson)
        }).ToArray();
        await WriteJsonAsync(Path.Combine(directory, "actions.json"), actions, options, token);

        var fileHashes = new Dictionary<string, object?>();
        foreach (var file in PromotionConstants.DataExportFileNames)
        {
            var bytes = await File.ReadAllBytesAsync(Path.Combine(directory, file), token);
            fileHashes[file] = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        }

        var totals = new Dictionary<string, object?>
        {
            ["ipoApplications"] = 2, ["ipoSharesRequested"] = 24, ["ipoSharesAllotted"] = 20,
            ["ipoProceedsNpr"] = 2000m, ["ipoRefundsNpr"] = 400m,
            ["dailyCandles"] = 2, ["tradingDaysWithTrades"] = 2, ["tradingDays"] = 2,
            ["emptyTradingDays"] = 0, ["trades"] = 2, ["tradeVolume"] = 5,
            ["tradeNotionalNpr"] = 510m, ["pricePoints"] = 2, ["openBuyReserveNpr"] = 0m,
            ["cancellations"] = 1, ["investors"] = 2, ["users"] = 4,
            ["deposits"] = 2, ["depositsNpr"] = 15000m, ["ledgerEntries"] = 10,
            ["investorCashNpr"] = 13000m, ["holdingsRows"] = 2, ["holdingsShares"] = 20,
            ["newsItems"] = 2, ["actions"] = 3, ["strategiesUsed"] = 1
        };
        var summary = new Dictionary<string, object?>
        {
            ["planVersion"] = PromotionConstants.PlanVersion,
            ["planHash"] = PromotionConstants.PlanHash,
            ["calendarSha256"] = "fixture-calendar-sha256",
            ["policyVersion"] = "hgen-lifecycle-policy-v4",
            ["seed"] = 20240101,
            ["baseDate"] = "2023-12-19",
            ["tradingStart"] = "2024-01-01",
            ["tradingEnd"] = "2024-01-02",
            ["company"] = new Dictionary<string, object?>
            {
                ["name"] = "Himalayan Green Energy", ["symbol"] = "HGEN", ["sector"] = "Energy",
                ["totalShares"] = 20, ["pricePerShare"] = 100m, ["minimumApplicationShares"] = 10,
                ["status"] = "Allotted", ["applicationsSubmitted"] = 2, ["sharesRequested"] = 24,
                ["sharesAllotted"] = 20, ["proceedsNpr"] = 2000m, ["refundsNpr"] = 400m,
                ["oversubscribed"] = true
            },
            ["totals"] = totals,
            ["verification"] = new Dictionary<string, object?>
            {
                ["passed"] = true,
                ["checks"] = new[] { "fixture" },
                ["totals"] = totals
            },
            ["checkpoint"] = new Dictionary<string, object?>
            {
                ["stage"] = "complete", ["position"] = 0,
                ["businessTimeUtc"] = new DateTime(2026, 12, 18, 9, 12, 3, DateTimeKind.Utc),
                ["committedBatches"] = 3
            },
            ["fileHashes"] = fileHashes,
            ["files"] = PromotionConstants.ExportFileNames,
            ["summaryWrittenLast"] = true
        };
        await WriteJsonAsync(Path.Combine(directory, "summary.json"), summary, options, token);
        var summaryBytes = await File.ReadAllBytesAsync(Path.Combine(directory, "summary.json"), token);
        return Convert.ToHexString(SHA256.HashData(summaryBytes)).ToLowerInvariant();
    }

    private static string EmailOf(int userId) => Users.Single(u => u.Id == userId).Email;

    private static async Task WriteJsonAsync(string path, object value, JsonSerializerOptions options,
        CancellationToken token) =>
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(value, options), token);
}
