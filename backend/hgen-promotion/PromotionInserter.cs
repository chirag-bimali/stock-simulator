using Npgsql;
using NpgsqlTypes;

namespace StockExchange.HgenPromotion;

internal static class PromotionInserter
{
    public static async Task<Dictionary<string, long>> InsertAllAsync(
        NpgsqlConnection source, NpgsqlTransaction sourceTx,
        NpgsqlConnection target, NpgsqlTransaction targetTx,
        SourceSnapshot snapshot, long runId, Dictionary<string, long> targetMaxIds,
        CancellationToken token)
    {
        var offsets = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var table in PromotionConstants.IdTableNames)
            offsets[table] = targetMaxIds[table];

        var userIds = new Dictionary<int, int>();
        var stockIds = new Dictionary<int, int>();
        var ipoIds = new Dictionary<int, int>();
        var orderIds = new Dictionary<int, int>();

        await using var mapCmd = new NpgsqlCommand("""
            INSERT INTO hgen_promotion_id_map (entity, source_id, target_id, row_sha256)
            VALUES (@entity, @source, @target, @hash)
            """, target, targetTx);
        var mapEntity = Db.Add(mapCmd, "entity", NpgsqlDbType.Text);
        var mapSource = Db.Add(mapCmd, "source", NpgsqlDbType.Bigint);
        var mapTarget = Db.Add(mapCmd, "target", NpgsqlDbType.Bigint);
        var mapHash = Db.Add(mapCmd, "hash", NpgsqlDbType.Text);
        await mapCmd.PrepareAsync(token);

        async Task InsertMapAsync(string entity, long sourceId, long targetId, string rowHash)
        {
            mapEntity.Value = entity;
            mapSource.Value = sourceId;
            mapTarget.Value = targetId;
            mapHash.Value = rowHash;
            await mapCmd.ExecuteNonQueryAsync(token);
        }

        static int TargetInt(long baseId, int sourceId, string label)
        {
            if (sourceId <= 0)
                throw new PromotionGateException("source-mismatch", $"Non-positive source id for {label}: {sourceId}");
            var targetId = checked(baseId + sourceId);
            if (targetId > int.MaxValue)
                throw new PromotionGateException("collision", $"Remapped id overflows int4 for {label}: {targetId}");
            return (int)targetId;
        }

        // Users: source PasswordHash is never selected or read; role is forced to Investor,
        // IsBot is false and a nonfunctional sentinel replaces any credential material.
        await using (var read = new NpgsqlCommand("""
            SELECT "Id", "FullName", "Email", "Role", "IsBot", "BotStyle", "WalletBalance", "JoinedAt"
            FROM "Users" ORDER BY "Id"
            """, source, sourceTx))
        await using (var reader = await read.ExecuteReaderAsync(token))
        await using (var insert = new NpgsqlCommand("""
            INSERT INTO "Users"
                ("Id", "FullName", "Email", "PasswordHash", "Role", "IsBot", "BotStyle", "WalletBalance", "JoinedAt")
            VALUES (@id, @name, @email, @hash, @role, @bot, @style, @wallet, @joined)
            """, target, targetTx))
        {
            var pId = Db.Add(insert, "id", NpgsqlDbType.Integer);
            var pName = Db.Add(insert, "name", NpgsqlDbType.Text);
            var pEmail = Db.Add(insert, "email", NpgsqlDbType.Text);
            var pHash = Db.Add(insert, "hash", NpgsqlDbType.Text);
            var pRole = Db.Add(insert, "role", NpgsqlDbType.Integer);
            var pBot = Db.Add(insert, "bot", NpgsqlDbType.Boolean);
            var pStyle = Db.Add(insert, "style", NpgsqlDbType.Text);
            var pWallet = Db.Add(insert, "wallet", NpgsqlDbType.Numeric);
            var pJoined = Db.Add(insert, "joined", NpgsqlDbType.TimestampTz);
            await insert.PrepareAsync(token);
            while (await reader.ReadAsync(token))
            {
                var sourceId = reader.GetInt32(0);
                var fullName = reader.GetString(1);
                var email = reader.GetString(2);
                var sourceRole = reader.GetInt32(3);
                var sourceBot = reader.GetBoolean(4);
                var botStyle = reader.GetString(5);
                var wallet = reader.GetDecimal(6);
                var joinedAt = RowHashing.Utc(reader.GetDateTime(7));
                if (sourceRole is not (1 or 2 or 3))
                    throw new PromotionGateException("source-mismatch", $"Unexpected source role {sourceRole} for user {sourceId}.");
                if (sourceBot)
                    throw new PromotionGateException("source-mismatch", $"Source user {sourceId} is a bot; aborting.");
                var targetId = TargetInt(offsets["Users"], sourceId, "User");
                if (!userIds.TryAdd(sourceId, targetId))
                    throw new PromotionGateException("source-mismatch", $"Duplicate source user id {sourceId}.");
                var rowHash = RowHashing.HashRow(sourceId, fullName, email, sourceRole, sourceBot, botStyle, wallet, joinedAt);
                pId.Value = targetId;
                pName.Value = fullName;
                pEmail.Value = email;
                pHash.Value = PromotionConstants.NonfunctionalPasswordSentinel;
                pRole.Value = PromotionConstants.InvestorRoleValue;
                pBot.Value = false;
                pStyle.Value = botStyle;
                pWallet.Value = wallet;
                pJoined.Value = joinedAt;
                await insert.ExecuteNonQueryAsync(token);
                await InsertMapAsync(PromotionConstants.EntityUser, sourceId, targetId, rowHash);
            }
        }

        // Stocks.
        await using (var read = new NpgsqlCommand("""
            SELECT "Id", "Symbol", "CompanyName", "Sector", "CurrentPrice", "PreviousClose",
                   "TotalShares", "IsActive", "ListedAt", "LastTickedDate"
            FROM "Stocks" ORDER BY "Id"
            """, source, sourceTx))
        await using (var reader = await read.ExecuteReaderAsync(token))
        await using (var insert = new NpgsqlCommand("""
            INSERT INTO "Stocks"
                ("Id", "Symbol", "CompanyName", "Sector", "CurrentPrice", "PreviousClose",
                 "TotalShares", "IsActive", "ListedAt", "LastTickedDate")
            VALUES (@id, @symbol, @name, @sector, @price, @prev, @total, @active, @listed, @ticked)
            """, target, targetTx))
        {
            var pId = Db.Add(insert, "id", NpgsqlDbType.Integer);
            var pSymbol = Db.Add(insert, "symbol", NpgsqlDbType.Text);
            var pName = Db.Add(insert, "name", NpgsqlDbType.Text);
            var pSector = Db.Add(insert, "sector", NpgsqlDbType.Text);
            var pPrice = Db.Add(insert, "price", NpgsqlDbType.Numeric);
            var pPrev = Db.Add(insert, "prev", NpgsqlDbType.Numeric);
            var pTotal = Db.Add(insert, "total", NpgsqlDbType.Bigint);
            var pActive = Db.Add(insert, "active", NpgsqlDbType.Boolean);
            var pListed = Db.Add(insert, "listed", NpgsqlDbType.TimestampTz);
            var pTicked = Db.Add(insert, "ticked", NpgsqlDbType.TimestampTz);
            await insert.PrepareAsync(token);
            while (await reader.ReadAsync(token))
            {
                var sourceId = reader.GetInt32(0);
                var symbol = reader.GetString(1);
                var name = reader.GetString(2);
                var sector = reader.GetString(3);
                var price = reader.GetDecimal(4);
                var prev = reader.GetDecimal(5);
                var total = reader.GetInt64(6);
                var active = reader.GetBoolean(7);
                var listed = RowHashing.Utc(reader.GetDateTime(8));
                var ticked = RowHashing.Utc(reader.GetDateTime(9));
                var targetId = TargetInt(offsets["Stocks"], sourceId, "Stock");
                if (!stockIds.TryAdd(sourceId, targetId))
                    throw new PromotionGateException("source-mismatch", $"Duplicate source stock id {sourceId}.");
                var rowHash = RowHashing.HashRow(sourceId, symbol, name, sector, price, prev, total, active, listed, ticked);
                pId.Value = targetId;
                pSymbol.Value = symbol;
                pName.Value = name;
                pSector.Value = sector;
                pPrice.Value = price;
                pPrev.Value = prev;
                pTotal.Value = total;
                pActive.Value = active;
                pListed.Value = listed;
                pTicked.Value = ticked;
                await insert.ExecuteNonQueryAsync(token);
                await InsertMapAsync(PromotionConstants.EntityStock, sourceId, targetId, rowHash);
            }
        }

        // IPO.
        await using (var read = new NpgsqlCommand("""
            SELECT "Id", "CompanyUserId", "CompanyName", "Symbol", "Sector", "Description",
                   "ContactEmail", "ContactPhone", "TotalShares", "SharesApplied", "PricePerShare",
                   "Status", "ProposedOpenDate", "OpenDate", "RejectionReason", "SubmittedAt",
                   "ReviewedAt", "OpenedAt", "AllottedAt"
            FROM "Ipos" ORDER BY "Id"
            """, source, sourceTx))
        await using (var reader = await read.ExecuteReaderAsync(token))
        await using (var insert = new NpgsqlCommand("""
            INSERT INTO "Ipos"
                ("Id", "CompanyUserId", "CompanyName", "Symbol", "Sector", "Description",
                 "ContactEmail", "ContactPhone", "TotalShares", "SharesApplied", "PricePerShare",
                 "Status", "ProposedOpenDate", "OpenDate", "RejectionReason", "SubmittedAt",
                 "ReviewedAt", "OpenedAt", "AllottedAt")
            VALUES (@id, @company_user, @name, @symbol, @sector, @description,
                    @contact_email, @contact_phone, @total, @applied, @price,
                    @status, @proposed, @open, @reason, @submitted,
                    @reviewed, @opened, @allotted)
            """, target, targetTx))
        {
            var pId = Db.Add(insert, "id", NpgsqlDbType.Integer);
            var pCompanyUser = Db.Add(insert, "company_user", NpgsqlDbType.Integer);
            var pName = Db.Add(insert, "name", NpgsqlDbType.Text);
            var pSymbol = Db.Add(insert, "symbol", NpgsqlDbType.Text);
            var pSector = Db.Add(insert, "sector", NpgsqlDbType.Text);
            var pDescription = Db.Add(insert, "description", NpgsqlDbType.Text);
            var pContactEmail = Db.Add(insert, "contact_email", NpgsqlDbType.Text);
            var pContactPhone = Db.Add(insert, "contact_phone", NpgsqlDbType.Text);
            var pTotal = Db.Add(insert, "total", NpgsqlDbType.Bigint);
            var pApplied = Db.Add(insert, "applied", NpgsqlDbType.Bigint);
            var pPrice = Db.Add(insert, "price", NpgsqlDbType.Numeric);
            var pStatus = Db.Add(insert, "status", NpgsqlDbType.Integer);
            var pProposed = Db.Add(insert, "proposed", NpgsqlDbType.TimestampTz);
            var pOpen = Db.Add(insert, "open", NpgsqlDbType.TimestampTz);
            var pReason = Db.Add(insert, "reason", NpgsqlDbType.Text);
            var pSubmitted = Db.Add(insert, "submitted", NpgsqlDbType.TimestampTz);
            var pReviewed = Db.Add(insert, "reviewed", NpgsqlDbType.TimestampTz);
            var pOpened = Db.Add(insert, "opened", NpgsqlDbType.TimestampTz);
            var pAllotted = Db.Add(insert, "allotted", NpgsqlDbType.TimestampTz);
            await insert.PrepareAsync(token);
            while (await reader.ReadAsync(token))
            {
                var sourceId = reader.GetInt32(0);
                var companySourceId = reader.GetInt32(1);
                var name = reader.GetString(2);
                var symbol = reader.GetString(3);
                var sector = reader.GetString(4);
                var description = reader.GetString(5);
                var contactEmail = reader.GetString(6);
                var contactPhone = reader.GetString(7);
                var total = reader.GetInt64(8);
                var applied = reader.GetInt64(9);
                var price = reader.GetDecimal(10);
                var status = reader.GetInt32(11);
                var proposed = RowHashing.Utc(reader.GetDateTime(12));
                var open = NullableUtc(reader, 13);
                var reason = reader.GetString(14);
                var submitted = RowHashing.Utc(reader.GetDateTime(15));
                var reviewed = NullableUtc(reader, 16);
                var opened = NullableUtc(reader, 17);
                var allotted = NullableUtc(reader, 18);
                if (!userIds.TryGetValue(companySourceId, out var companyTargetId))
                    throw new PromotionGateException("source-mismatch", $"IPO references missing source user {companySourceId}.");
                var targetId = TargetInt(offsets["Ipos"], sourceId, "Ipo");
                if (!ipoIds.TryAdd(sourceId, targetId))
                    throw new PromotionGateException("source-mismatch", $"Duplicate source IPO id {sourceId}.");
                var rowHash = RowHashing.HashRow(sourceId, companySourceId, name, symbol, sector, description,
                    contactEmail, contactPhone, total, applied, price, status, proposed, open, reason,
                    submitted, reviewed, opened, allotted);
                pId.Value = targetId;
                pCompanyUser.Value = companyTargetId;
                pName.Value = name;
                pSymbol.Value = symbol;
                pSector.Value = sector;
                pDescription.Value = description;
                pContactEmail.Value = contactEmail;
                pContactPhone.Value = contactPhone;
                pTotal.Value = total;
                pApplied.Value = applied;
                pPrice.Value = price;
                pStatus.Value = status;
                pProposed.Value = proposed;
                pOpen.Value = Db.Value(open);
                pReason.Value = reason;
                pSubmitted.Value = submitted;
                pReviewed.Value = Db.Value(reviewed);
                pOpened.Value = Db.Value(opened);
                pAllotted.Value = Db.Value(allotted);
                await insert.ExecuteNonQueryAsync(token);
                await InsertMapAsync(PromotionConstants.EntityIpo, sourceId, targetId, rowHash);
            }
        }

        // IPO applications.
        await using (var read = new NpgsqlCommand("""
            SELECT "Id", "IpoId", "UserId", "SharesRequested", "SharesAllotted", "AmountPaid", "Status", "AppliedAt"
            FROM "IpoApplications" ORDER BY "Id"
            """, source, sourceTx))
        await using (var reader = await read.ExecuteReaderAsync(token))
        await using (var insert = new NpgsqlCommand("""
            INSERT INTO "IpoApplications"
                ("Id", "IpoId", "UserId", "SharesRequested", "SharesAllotted", "AmountPaid", "Status", "AppliedAt")
            VALUES (@id, @ipo, @user, @requested, @allotted, @paid, @status, @applied)
            """, target, targetTx))
        {
            var pId = Db.Add(insert, "id", NpgsqlDbType.Integer);
            var pIpo = Db.Add(insert, "ipo", NpgsqlDbType.Integer);
            var pUser = Db.Add(insert, "user", NpgsqlDbType.Integer);
            var pRequested = Db.Add(insert, "requested", NpgsqlDbType.Bigint);
            var pAllotted = Db.Add(insert, "allotted", NpgsqlDbType.Bigint);
            var pPaid = Db.Add(insert, "paid", NpgsqlDbType.Numeric);
            var pStatus = Db.Add(insert, "status", NpgsqlDbType.Integer);
            var pApplied = Db.Add(insert, "applied", NpgsqlDbType.TimestampTz);
            await insert.PrepareAsync(token);
            while (await reader.ReadAsync(token))
            {
                var sourceId = reader.GetInt32(0);
                var ipoSourceId = reader.GetInt32(1);
                var userSourceId = reader.GetInt32(2);
                var requested = reader.GetInt64(3);
                var allotted = reader.GetInt64(4);
                var paid = reader.GetDecimal(5);
                var status = reader.GetInt32(6);
                var applied = RowHashing.Utc(reader.GetDateTime(7));
                if (!ipoIds.TryGetValue(ipoSourceId, out var ipoTargetId))
                    throw new PromotionGateException("source-mismatch", $"Application references missing source IPO {ipoSourceId}.");
                if (!userIds.TryGetValue(userSourceId, out var userTargetId))
                    throw new PromotionGateException("source-mismatch", $"Application references missing source user {userSourceId}.");
                var targetId = TargetInt(offsets["IpoApplications"], sourceId, "IpoApplication");
                var rowHash = RowHashing.HashRow(sourceId, ipoSourceId, userSourceId, requested, allotted, paid, status, applied);
                pId.Value = targetId;
                pIpo.Value = ipoTargetId;
                pUser.Value = userTargetId;
                pRequested.Value = requested;
                pAllotted.Value = allotted;
                pPaid.Value = paid;
                pStatus.Value = status;
                pApplied.Value = applied;
                await insert.ExecuteNonQueryAsync(token);
                await InsertMapAsync(PromotionConstants.EntityIpoApplication, sourceId, targetId, rowHash);
            }
        }

        // Deposits.
        await using (var read = new NpgsqlCommand("""
            SELECT "Id", "UserId", "Amount", "Method", "Status", "ReferenceId", "MadeAt"
            FROM "Deposits" ORDER BY "Id"
            """, source, sourceTx))
        await using (var reader = await read.ExecuteReaderAsync(token))
        await using (var insert = new NpgsqlCommand("""
            INSERT INTO "Deposits" ("Id", "UserId", "Amount", "Method", "Status", "ReferenceId", "MadeAt")
            VALUES (@id, @user, @amount, @method, @status, @reference, @made)
            """, target, targetTx))
        {
            var pId = Db.Add(insert, "id", NpgsqlDbType.Integer);
            var pUser = Db.Add(insert, "user", NpgsqlDbType.Integer);
            var pAmount = Db.Add(insert, "amount", NpgsqlDbType.Numeric);
            var pMethod = Db.Add(insert, "method", NpgsqlDbType.Integer);
            var pStatus = Db.Add(insert, "status", NpgsqlDbType.Integer);
            var pReference = Db.Add(insert, "reference", NpgsqlDbType.Text);
            var pMade = Db.Add(insert, "made", NpgsqlDbType.TimestampTz);
            await insert.PrepareAsync(token);
            while (await reader.ReadAsync(token))
            {
                var sourceId = reader.GetInt32(0);
                var userSourceId = reader.GetInt32(1);
                var amount = reader.GetDecimal(2);
                var method = reader.GetInt32(3);
                var status = reader.GetInt32(4);
                var reference = reader.GetString(5);
                var made = RowHashing.Utc(reader.GetDateTime(6));
                if (!userIds.TryGetValue(userSourceId, out var userTargetId))
                    throw new PromotionGateException("source-mismatch", $"Deposit references missing source user {userSourceId}.");
                var targetId = TargetInt(offsets["Deposits"], sourceId, "Deposit");
                var rowHash = RowHashing.HashRow(sourceId, userSourceId, amount, method, status, reference, made);
                pId.Value = targetId;
                pUser.Value = userTargetId;
                pAmount.Value = amount;
                pMethod.Value = method;
                pStatus.Value = status;
                pReference.Value = reference;
                pMade.Value = made;
                await insert.ExecuteNonQueryAsync(token);
                await InsertMapAsync(PromotionConstants.EntityDeposit, sourceId, targetId, rowHash);
            }
        }

        // Orders.
        await using (var read = new NpgsqlCommand("""
            SELECT "Id", "UserId", "StockId", "Side", "Type", "Status", "Quantity", "LimitPrice",
                   "FilledQuantity", "FilledAmount", "ReservedCash", "CreatedAt", "ClosedAt"
            FROM "Orders" ORDER BY "Id"
            """, source, sourceTx))
        await using (var reader = await read.ExecuteReaderAsync(token))
        await using (var insert = new NpgsqlCommand("""
            INSERT INTO "Orders"
                ("Id", "UserId", "StockId", "Side", "Type", "Status", "Quantity", "LimitPrice",
                 "FilledQuantity", "FilledAmount", "ReservedCash", "CreatedAt", "ClosedAt")
            VALUES (@id, @user, @stock, @side, @type, @status, @quantity, @limit,
                    @filled_qty, @filled_amount, @reserved, @created, @closed)
            """, target, targetTx))
        {
            var pId = Db.Add(insert, "id", NpgsqlDbType.Integer);
            var pUser = Db.Add(insert, "user", NpgsqlDbType.Integer);
            var pStock = Db.Add(insert, "stock", NpgsqlDbType.Integer);
            var pSide = Db.Add(insert, "side", NpgsqlDbType.Integer);
            var pType = Db.Add(insert, "type", NpgsqlDbType.Integer);
            var pStatus = Db.Add(insert, "status", NpgsqlDbType.Integer);
            var pQuantity = Db.Add(insert, "quantity", NpgsqlDbType.Bigint);
            var pLimit = Db.Add(insert, "limit", NpgsqlDbType.Numeric);
            var pFilledQty = Db.Add(insert, "filled_qty", NpgsqlDbType.Bigint);
            var pFilledAmount = Db.Add(insert, "filled_amount", NpgsqlDbType.Numeric);
            var pReserved = Db.Add(insert, "reserved", NpgsqlDbType.Numeric);
            var pCreated = Db.Add(insert, "created", NpgsqlDbType.TimestampTz);
            var pClosed = Db.Add(insert, "closed", NpgsqlDbType.TimestampTz);
            await insert.PrepareAsync(token);
            while (await reader.ReadAsync(token))
            {
                var sourceId = reader.GetInt32(0);
                var userSourceId = reader.GetInt32(1);
                var stockSourceId = reader.GetInt32(2);
                var side = reader.GetInt32(3);
                var type = reader.GetInt32(4);
                var status = reader.GetInt32(5);
                var quantity = reader.GetInt64(6);
                var limit = reader.GetDecimal(7);
                var filledQty = reader.GetInt64(8);
                var filledAmount = reader.GetDecimal(9);
                var reserved = reader.GetDecimal(10);
                var created = RowHashing.Utc(reader.GetDateTime(11));
                var closed = NullableUtc(reader, 12);
                if (status == 0)
                    throw new PromotionGateException("source-mismatch", $"Source order {sourceId} is open; refusing to import.");
                if (!userIds.TryGetValue(userSourceId, out var userTargetId))
                    throw new PromotionGateException("source-mismatch", $"Order references missing source user {userSourceId}.");
                if (!stockIds.TryGetValue(stockSourceId, out var stockTargetId))
                    throw new PromotionGateException("source-mismatch", $"Order references missing source stock {stockSourceId}.");
                var targetId = TargetInt(offsets["Orders"], sourceId, "Order");
                if (!orderIds.TryAdd(sourceId, targetId))
                    throw new PromotionGateException("source-mismatch", $"Duplicate source order id {sourceId}.");
                var rowHash = RowHashing.HashRow(sourceId, userSourceId, stockSourceId, side, type, status,
                    quantity, limit, filledQty, filledAmount, reserved, created, closed);
                pId.Value = targetId;
                pUser.Value = userTargetId;
                pStock.Value = stockTargetId;
                pSide.Value = side;
                pType.Value = type;
                pStatus.Value = status;
                pQuantity.Value = quantity;
                pLimit.Value = limit;
                pFilledQty.Value = filledQty;
                pFilledAmount.Value = filledAmount;
                pReserved.Value = reserved;
                pCreated.Value = created;
                pClosed.Value = Db.Value(closed);
                await insert.ExecuteNonQueryAsync(token);
                await InsertMapAsync(PromotionConstants.EntityOrder, sourceId, targetId, rowHash);
            }
        }

        // Trades (fills).
        await using (var read = new NpgsqlCommand("""
            SELECT "Id", "StockId", "BuyOrderId", "SellOrderId", "BuyerId", "SellerId",
                   "Quantity", "Price", "TotalValue", "TradedAt"
            FROM "Trades" ORDER BY "Id"
            """, source, sourceTx))
        await using (var reader = await read.ExecuteReaderAsync(token))
        await using (var insert = new NpgsqlCommand("""
            INSERT INTO "Trades"
                ("Id", "StockId", "BuyOrderId", "SellOrderId", "BuyerId", "SellerId",
                 "Quantity", "Price", "TotalValue", "TradedAt")
            VALUES (@id, @stock, @buy_order, @sell_order, @buyer, @seller,
                    @quantity, @price, @total, @traded)
            """, target, targetTx))
        {
            var pId = Db.Add(insert, "id", NpgsqlDbType.Integer);
            var pStock = Db.Add(insert, "stock", NpgsqlDbType.Integer);
            var pBuyOrder = Db.Add(insert, "buy_order", NpgsqlDbType.Integer);
            var pSellOrder = Db.Add(insert, "sell_order", NpgsqlDbType.Integer);
            var pBuyer = Db.Add(insert, "buyer", NpgsqlDbType.Integer);
            var pSeller = Db.Add(insert, "seller", NpgsqlDbType.Integer);
            var pQuantity = Db.Add(insert, "quantity", NpgsqlDbType.Bigint);
            var pPrice = Db.Add(insert, "price", NpgsqlDbType.Numeric);
            var pTotal = Db.Add(insert, "total", NpgsqlDbType.Numeric);
            var pTraded = Db.Add(insert, "traded", NpgsqlDbType.TimestampTz);
            await insert.PrepareAsync(token);
            while (await reader.ReadAsync(token))
            {
                var sourceId = reader.GetInt32(0);
                var stockSourceId = reader.GetInt32(1);
                var buyOrderSourceId = reader.GetInt32(2);
                var sellOrderSourceId = reader.GetInt32(3);
                var buyerSourceId = reader.GetInt32(4);
                var sellerSourceId = reader.GetInt32(5);
                var quantity = reader.GetInt64(6);
                var price = reader.GetDecimal(7);
                var total = reader.GetDecimal(8);
                var traded = RowHashing.Utc(reader.GetDateTime(9));
                if (!stockIds.TryGetValue(stockSourceId, out var stockTargetId))
                    throw new PromotionGateException("source-mismatch", $"Trade references missing source stock {stockSourceId}.");
                if (!orderIds.TryGetValue(buyOrderSourceId, out var buyOrderTargetId) ||
                    !orderIds.TryGetValue(sellOrderSourceId, out var sellOrderTargetId))
                    throw new PromotionGateException("source-mismatch", "Trade references a missing source order.");
                if (!userIds.TryGetValue(buyerSourceId, out var buyerTargetId) ||
                    !userIds.TryGetValue(sellerSourceId, out var sellerTargetId))
                    throw new PromotionGateException("source-mismatch", "Trade references a missing source user.");
                var targetId = TargetInt(offsets["Trades"], sourceId, "Trade");
                var rowHash = RowHashing.HashRow(sourceId, stockSourceId, buyOrderSourceId, sellOrderSourceId,
                    buyerSourceId, sellerSourceId, quantity, price, total, traded);
                pId.Value = targetId;
                pStock.Value = stockTargetId;
                pBuyOrder.Value = buyOrderTargetId;
                pSellOrder.Value = sellOrderTargetId;
                pBuyer.Value = buyerTargetId;
                pSeller.Value = sellerTargetId;
                pQuantity.Value = quantity;
                pPrice.Value = price;
                pTotal.Value = total;
                pTraded.Value = traded;
                await insert.ExecuteNonQueryAsync(token);
                await InsertMapAsync(PromotionConstants.EntityTrade, sourceId, targetId, rowHash);
            }
        }

        // Holdings.
        await using (var read = new NpgsqlCommand("""
            SELECT "Id", "UserId", "StockId", "Quantity", "AverageBuyPrice"
            FROM "Holdings" ORDER BY "Id"
            """, source, sourceTx))
        await using (var reader = await read.ExecuteReaderAsync(token))
        await using (var insert = new NpgsqlCommand("""
            INSERT INTO "Holdings" ("Id", "UserId", "StockId", "Quantity", "AverageBuyPrice")
            VALUES (@id, @user, @stock, @quantity, @average)
            """, target, targetTx))
        {
            var pId = Db.Add(insert, "id", NpgsqlDbType.Integer);
            var pUser = Db.Add(insert, "user", NpgsqlDbType.Integer);
            var pStock = Db.Add(insert, "stock", NpgsqlDbType.Integer);
            var pQuantity = Db.Add(insert, "quantity", NpgsqlDbType.Bigint);
            var pAverage = Db.Add(insert, "average", NpgsqlDbType.Numeric);
            await insert.PrepareAsync(token);
            while (await reader.ReadAsync(token))
            {
                var sourceId = reader.GetInt32(0);
                var userSourceId = reader.GetInt32(1);
                var stockSourceId = reader.GetInt32(2);
                var quantity = reader.GetInt64(3);
                var average = reader.GetDecimal(4);
                if (!userIds.TryGetValue(userSourceId, out var userTargetId) ||
                    !stockIds.TryGetValue(stockSourceId, out var stockTargetId))
                    throw new PromotionGateException("source-mismatch", "Holding references a missing source user or stock.");
                var targetId = TargetInt(offsets["Holdings"], sourceId, "Holding");
                var rowHash = RowHashing.HashRow(sourceId, userSourceId, stockSourceId, quantity, average);
                pId.Value = targetId;
                pUser.Value = userTargetId;
                pStock.Value = stockTargetId;
                pQuantity.Value = quantity;
                pAverage.Value = average;
                await insert.ExecuteNonQueryAsync(token);
                await InsertMapAsync(PromotionConstants.EntityHolding, sourceId, targetId, rowHash);
            }
        }

        // Ledger entries.
        await using (var read = new NpgsqlCommand("""
            SELECT "Id", "UserId", "Type", "Description", "Amount", "BalanceAfter", "ReferenceId", "HappenedAt"
            FROM "LedgerEntries" ORDER BY "Id"
            """, source, sourceTx))
        await using (var reader = await read.ExecuteReaderAsync(token))
        await using (var insert = new NpgsqlCommand("""
            INSERT INTO "LedgerEntries"
                ("Id", "UserId", "Type", "Description", "Amount", "BalanceAfter", "ReferenceId", "HappenedAt")
            VALUES (@id, @user, @type, @description, @amount, @balance, @reference, @happened)
            """, target, targetTx))
        {
            var pId = Db.Add(insert, "id", NpgsqlDbType.Integer);
            var pUser = Db.Add(insert, "user", NpgsqlDbType.Integer);
            var pType = Db.Add(insert, "type", NpgsqlDbType.Text);
            var pDescription = Db.Add(insert, "description", NpgsqlDbType.Text);
            var pAmount = Db.Add(insert, "amount", NpgsqlDbType.Numeric);
            var pBalance = Db.Add(insert, "balance", NpgsqlDbType.Numeric);
            var pReference = Db.Add(insert, "reference", NpgsqlDbType.Text);
            var pHappened = Db.Add(insert, "happened", NpgsqlDbType.TimestampTz);
            await insert.PrepareAsync(token);
            while (await reader.ReadAsync(token))
            {
                var sourceId = reader.GetInt32(0);
                var userSourceId = reader.GetInt32(1);
                var type = reader.GetString(2);
                var description = reader.GetString(3);
                var amount = reader.GetDecimal(4);
                var balance = reader.GetDecimal(5);
                var reference = reader.GetString(6);
                var happened = RowHashing.Utc(reader.GetDateTime(7));
                if (!userIds.TryGetValue(userSourceId, out var userTargetId))
                    throw new PromotionGateException("source-mismatch", $"Ledger entry references missing source user {userSourceId}.");
                var targetId = TargetInt(offsets["LedgerEntries"], sourceId, "LedgerEntry");
                var rowHash = RowHashing.HashRow(sourceId, userSourceId, type, description, amount, balance, reference, happened);
                pId.Value = targetId;
                pUser.Value = userTargetId;
                pType.Value = type;
                pDescription.Value = description;
                pAmount.Value = amount;
                pBalance.Value = balance;
                pReference.Value = reference;
                pHappened.Value = happened;
                await insert.ExecuteNonQueryAsync(token);
                await InsertMapAsync(PromotionConstants.EntityLedgerEntry, sourceId, targetId, rowHash);
            }
        }

        // Price points.
        await using (var read = new NpgsqlCommand("""
            SELECT "Id", "StockId", "Price", "RecordedAt" FROM "PricePoints" ORDER BY "Id"
            """, source, sourceTx))
        await using (var reader = await read.ExecuteReaderAsync(token))
        await using (var insert = new NpgsqlCommand("""
            INSERT INTO "PricePoints" ("Id", "StockId", "Price", "RecordedAt")
            VALUES (@id, @stock, @price, @recorded)
            """, target, targetTx))
        {
            var pId = Db.Add(insert, "id", NpgsqlDbType.Integer);
            var pStock = Db.Add(insert, "stock", NpgsqlDbType.Integer);
            var pPrice = Db.Add(insert, "price", NpgsqlDbType.Numeric);
            var pRecorded = Db.Add(insert, "recorded", NpgsqlDbType.TimestampTz);
            await insert.PrepareAsync(token);
            while (await reader.ReadAsync(token))
            {
                var sourceId = reader.GetInt32(0);
                var stockSourceId = reader.GetInt32(1);
                var price = reader.GetDecimal(2);
                var recorded = RowHashing.Utc(reader.GetDateTime(3));
                if (!stockIds.TryGetValue(stockSourceId, out var stockTargetId))
                    throw new PromotionGateException("source-mismatch", $"Price point references missing source stock {stockSourceId}.");
                var targetId = TargetInt(offsets["PricePoints"], sourceId, "PricePoint");
                var rowHash = RowHashing.HashRow(sourceId, stockSourceId, price, recorded);
                pId.Value = targetId;
                pStock.Value = stockTargetId;
                pPrice.Value = price;
                pRecorded.Value = recorded;
                await insert.ExecuteNonQueryAsync(token);
                await InsertMapAsync(PromotionConstants.EntityPricePoint, sourceId, targetId, rowHash);
            }
        }

        // Watchlist rows (if any).
        await using (var read = new NpgsqlCommand("""
            SELECT "Id", "UserId", "StockId", "AddedAt" FROM "WatchlistItems" ORDER BY "Id"
            """, source, sourceTx))
        await using (var reader = await read.ExecuteReaderAsync(token))
        await using (var insert = new NpgsqlCommand("""
            INSERT INTO "WatchlistItems" ("Id", "UserId", "StockId", "AddedAt")
            VALUES (@id, @user, @stock, @added)
            """, target, targetTx))
        {
            var pId = Db.Add(insert, "id", NpgsqlDbType.Integer);
            var pUser = Db.Add(insert, "user", NpgsqlDbType.Integer);
            var pStock = Db.Add(insert, "stock", NpgsqlDbType.Integer);
            var pAdded = Db.Add(insert, "added", NpgsqlDbType.TimestampTz);
            await insert.PrepareAsync(token);
            while (await reader.ReadAsync(token))
            {
                var sourceId = reader.GetInt32(0);
                var userSourceId = reader.GetInt32(1);
                var stockSourceId = reader.GetInt32(2);
                var added = RowHashing.Utc(reader.GetDateTime(3));
                if (!userIds.TryGetValue(userSourceId, out var userTargetId) ||
                    !stockIds.TryGetValue(stockSourceId, out var stockTargetId))
                    throw new PromotionGateException("source-mismatch", "Watchlist row references a missing source user or stock.");
                var targetId = TargetInt(offsets["WatchlistItems"], sourceId, "WatchlistItem");
                var rowHash = RowHashing.HashRow(sourceId, userSourceId, stockSourceId, added);
                pId.Value = targetId;
                pUser.Value = userTargetId;
                pStock.Value = stockTargetId;
                pAdded.Value = added;
                await insert.ExecuteNonQueryAsync(token);
                await InsertMapAsync(PromotionConstants.EntityWatchlistItem, sourceId, targetId, rowHash);
            }
        }

        // Private news evidence (never inserted into global "NewsItems").
        await using (var read = new NpgsqlCommand("""
            SELECT "Id", "Headline", "CreatedAt" FROM "NewsItems" ORDER BY "Id"
            """, source, sourceTx))
        await using (var reader = await read.ExecuteReaderAsync(token))
        await using (var insert = new NpgsqlCommand("""
            INSERT INTO hgen_promotion_news (source_id, run_id, headline, created_at_utc, row_sha256)
            VALUES (@source, @run, @headline, @created, @hash)
            """, target, targetTx))
        {
            var pSource = Db.Add(insert, "source", NpgsqlDbType.Bigint);
            var pRun = Db.Add(insert, "run", NpgsqlDbType.Bigint);
            var pHeadline = Db.Add(insert, "headline", NpgsqlDbType.Text);
            var pCreated = Db.Add(insert, "created", NpgsqlDbType.TimestampTz);
            var pHash = Db.Add(insert, "hash", NpgsqlDbType.Text);
            pRun.Value = runId;
            await insert.PrepareAsync(token);
            while (await reader.ReadAsync(token))
            {
                var sourceId = reader.GetInt32(0);
                var headline = reader.GetString(1);
                var created = RowHashing.Utc(reader.GetDateTime(2));
                var rowHash = RowHashing.HashRow(sourceId, headline, created);
                pSource.Value = (long)sourceId;
                pHeadline.Value = headline;
                pCreated.Value = created;
                pHash.Value = rowHash;
                await insert.ExecuteNonQueryAsync(token);
            }
        }

        // Private action evidence (never exposed as global app data).
        await using (var read = new NpgsqlCommand("""
            SELECT id, action_key, stage, business_time_utc, kind, details::text, recorded_at_utc
            FROM hgen_lifecycle_actions ORDER BY id
            """, source, sourceTx))
        await using (var reader = await read.ExecuteReaderAsync(token))
        await using (var insert = new NpgsqlCommand("""
            INSERT INTO hgen_promotion_actions
                (source_id, run_id, action_key, stage, business_time_utc, kind, details, recorded_at_utc, row_sha256)
            VALUES (@source, @run, @key, @stage, @time, @kind, CAST(@details AS jsonb), @recorded, @hash)
            """, target, targetTx))
        {
            var pSource = Db.Add(insert, "source", NpgsqlDbType.Bigint);
            var pRun = Db.Add(insert, "run", NpgsqlDbType.Bigint);
            var pKey = Db.Add(insert, "key", NpgsqlDbType.Text);
            var pStage = Db.Add(insert, "stage", NpgsqlDbType.Text);
            var pTime = Db.Add(insert, "time", NpgsqlDbType.TimestampTz);
            var pKind = Db.Add(insert, "kind", NpgsqlDbType.Text);
            var pDetails = Db.Add(insert, "details", NpgsqlDbType.Text);
            var pRecorded = Db.Add(insert, "recorded", NpgsqlDbType.TimestampTz);
            var pHash = Db.Add(insert, "hash", NpgsqlDbType.Text);
            pRun.Value = runId;
            await insert.PrepareAsync(token);
            while (await reader.ReadAsync(token))
            {
                var sourceId = reader.GetInt64(0);
                var actionKey = reader.GetString(1);
                var stage = reader.GetString(2);
                var businessTime = RowHashing.Utc(reader.GetDateTime(3));
                var kind = reader.GetString(4);
                var details = reader.GetString(5);
                var recorded = RowHashing.Utc(reader.GetDateTime(6));
                var rowHash = RowHashing.HashRow(sourceId, actionKey, stage, businessTime, kind, details, recorded);
                pSource.Value = sourceId;
                pKey.Value = actionKey;
                pStage.Value = stage;
                pTime.Value = businessTime;
                pKind.Value = kind;
                pDetails.Value = details;
                pRecorded.Value = recorded;
                pHash.Value = rowHash;
                await insert.ExecuteNonQueryAsync(token);
            }
        }

        return offsets;
    }

    public static async Task AdvanceSequencesAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        CancellationToken token)
    {
        foreach (var table in PromotionConstants.IdTableNames)
        {
            var sequence = await Db.StringAsync(connection, transaction,
                "SELECT pg_get_serial_sequence(@table, 'Id')", token,
                cmd => Db.Add(cmd, "table", NpgsqlDbType.Text).Value = "public.\"" + table + "\"");
            if (string.IsNullOrWhiteSpace(sequence))
                throw new PromotionGateException("schema", $"Target table \"{table}\" has no identity/serial sequence.");
            var escaped = sequence.Replace("'", "''");
            var sql = $"SELECT setval('{escaped}', GREATEST((SELECT COALESCE(MAX(\"Id\"),0) FROM \"{table}\"), (SELECT last_value FROM {sequence})), true)";
            await Db.LongAsync(connection, transaction, sql, token);
        }
    }

    private static DateTime? NullableUtc(NpgsqlDataReader reader, int index) =>
        reader.IsDBNull(index) ? null : RowHashing.Utc(reader.GetDateTime(index));
}
