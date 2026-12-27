using Microsoft.EntityFrameworkCore;
using Npgsql;
using StockExchange.Api.ManagedCompose;
using StockExchange.Domain.Entities;
using StockExchange.Domain.Enums;
using StockExchange.Infrastructure;

if (args.Length != 1)
    throw new Exception("Usage: ManagedCompose <private-postgres-socket-directory>");

await CheckManagedConfigurationFailsClosed();
await CheckDatabaseWaitHasDeadline(args[0]);
await CheckFreshInitializationIsBoundedToOneKnownEmptyTarget(args[0]);
await CheckImportedTargetIsValidatedWithoutSeeding(args[0]);
await CheckIncompleteImportIsRejectedWithoutMarking(args[0]);
await CheckMissingExpansionSchemaIsRejectedWithoutMarking(args[0]);
await CheckPartialExpansionSchemaIsRejectedWithoutMarking(args[0]);
await CheckEmptyImportIsRejectedWithoutMarking(args[0]);
await CheckIncompatibleColumnTypeIsRejectedWithoutMarking(args[0]);
await CheckMissingUniqueIndexIsRejectedWithoutMarking(args[0]);
await CheckAdditivePaymentTablesRemainCompatible(args[0]);
await CheckAdditiveExpansionSchemaRemainsCompatible(args[0]);
await CheckUnexpectedRelationIsRejectedByImportAndReadiness(args[0]);
await CheckUnexpectedTableIsRejectedByImportAndReadiness(args[0]);
await CheckUnexpectedColumnIsRejectedByImportAndReadiness(args[0]);
Console.WriteLine("PASS: managed Compose lifecycle integration checks");

static Task CheckManagedConfigurationFailsClosed()
{
    var invalid = new Dictionary<string, string?>
    {
        [ManagedDatabaseSettings.ModeVariable] = "serve",
        [ManagedDatabaseSettings.ExpectedDatabaseIdVariable] = "e51e10f6-e305-4963-87ec-4c44b498a2e3",
        [ManagedDatabaseSettings.ExpectedDatabaseNameVariable] = "managed_compose_test"
    };

    ExpectThrows<InvalidOperationException>(
        () => ManagedDatabaseSettings.LoadFromEnvironment(name => invalid.GetValueOrDefault(name)),
        "managed mode requires an explicit database connection string");

    var mismatch = new Dictionary<string, string?>(invalid)
    {
        [ManagedDatabaseSettings.ConnectionStringVariable] = "Host=127.0.0.1;Database=another_database;Username=test;Password=test"
    };
    ExpectThrows<InvalidOperationException>(
        () => ManagedDatabaseSettings.LoadFromEnvironment(name => mismatch.GetValueOrDefault(name)),
        "managed mode must reject a connection string targeting a different database");

    var valid = new Dictionary<string, string?>(invalid)
    {
        [ManagedDatabaseSettings.ConnectionStringVariable] = "Host=127.0.0.1;Database=managed_compose_test;Username=test;Password=test"
    };
    var missingIdentity = new Dictionary<string, string?>(invalid)
    {
        [ManagedDatabaseSettings.ConnectionStringVariable] = "Host=127.0.0.1;Database=managed_compose_test;Username=test;Password=test"
    };
    missingIdentity.Remove(ManagedDatabaseSettings.ExpectedDatabaseIdVariable);
    ExpectThrows<InvalidOperationException>(
        () => ManagedDatabaseSettings.LoadFromEnvironment(name => missingIdentity.GetValueOrDefault(name)),
        "managed mode requires an expected database UUID");
    var missingName = new Dictionary<string, string?>(valid);
    missingName.Remove(ManagedDatabaseSettings.ExpectedDatabaseNameVariable);
    ExpectThrows<InvalidOperationException>(
        () => ManagedDatabaseSettings.LoadFromEnvironment(name => missingName.GetValueOrDefault(name)),
        "managed mode requires an expected database name");

    var settings = ManagedDatabaseSettings.LoadFromEnvironment(name => valid.GetValueOrDefault(name))
        ?? throw new Exception("managed mode should load explicit settings");
    Equal(false, settings.EnableBotTrader, "bot trader default in managed serve mode");
    Equal(false, settings.EnableIpoOpening, "IPO opening default in managed serve mode");

    var enabledWorkers = new Dictionary<string, string?>(valid)
    {
        [ManagedDatabaseSettings.EnableBotTraderVariable] = "true",
        [ManagedDatabaseSettings.EnableIpoOpeningVariable] = "true"
    };
    var enabled = ManagedDatabaseSettings.LoadFromEnvironment(name => enabledWorkers.GetValueOrDefault(name))
        ?? throw new Exception("managed serve settings should load explicit worker flags");
    Equal(true, enabled.EnableBotTrader, "explicit bot trader enablement");
    Equal(true, enabled.EnableIpoOpening, "explicit IPO opening enablement");

    var initWithWorker = new Dictionary<string, string?>(valid)
    {
        [ManagedDatabaseSettings.ModeVariable] = "initialize-fresh",
        [ManagedDatabaseSettings.EnableBotTraderVariable] = "true"
    };
    ExpectThrows<InvalidOperationException>(
        () => ManagedDatabaseSettings.LoadFromEnvironment(name => initWithWorker.GetValueOrDefault(name)),
        "workers must not be enabled during one-shot initialization");

    if (ManagedDatabaseSettings.LoadFromEnvironment(_ => null) is not null)
        throw new Exception("unset managed mode must preserve the legacy path");
    Console.WriteLine("PASS: managed configuration is explicit, database-bound, and disables workers by default");
    return Task.CompletedTask;
}

static async Task CheckDatabaseWaitHasDeadline(string socketDirectory)
{
    var connectionString = new NpgsqlConnectionStringBuilder
    {
        Host = Path.Combine(socketDirectory, "missing-socket"),
        Username = "managed_test",
        Database = "unavailable",
        Pooling = false,
        Timeout = 1,
        CommandTimeout = 1
    }.ConnectionString;
    var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connectionString).Options;
    await using var db = new AppDbContext(options);
    await ExpectThrowsAsync<TimeoutException>(
        () => ManagedDatabaseLifecycle.WaitForDatabaseAsync(db, TimeSpan.FromMilliseconds(100)),
        "managed startup must stop waiting after its deadline");
    Console.WriteLine("PASS: managed database startup wait has a fixed deadline");
}

static async Task CheckFreshInitializationIsBoundedToOneKnownEmptyTarget(string socketDirectory)
{
    const string databaseName = "managed_fresh";
    await CreateDatabaseAsync(socketDirectory, databaseName);
    var databaseId = Guid.Parse("e51e10f6-e305-4963-87ec-4c44b498a2e3");
    var settings = new ManagedDatabaseSettings(ManagedDatabaseMode.InitializeFresh, databaseId, databaseName,
        DatabaseConnection(socketDirectory, databaseName), false, false);
    var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(settings.ConnectionString).Options;

    await using (var db = new AppDbContext(options))
    {
        var lifecycle = new ManagedDatabaseLifecycle(db, settings);
        var privatePassword = Guid.NewGuid().ToString("N");
        await lifecycle.InitializeFreshAsync(privatePassword);
        await lifecycle.ValidateReadyAsync();

        Equal(4, await db.Users.CountAsync(user => user.IsBot), "fresh trading bots");
        var admin = await db.Users.SingleAsync(user => !user.IsBot);
        Equal(UserRole.Admin, admin.Role, "only human seed is the administrator");
        Equal(true, BCrypt.Net.BCrypt.Verify(privatePassword, admin.PasswordHash), "private admin password");
        Equal(5, await db.Stocks.CountAsync(), "fresh seed stocks");
        Equal(20, await db.Holdings.CountAsync(), "fresh seed bot holdings");

        await ExpectThrowsAsync<InvalidOperationException>(() => lifecycle.InitializeFreshAsync(privatePassword),
            "fresh initialization must reject a second run against an initialized target");
        Equal(5, await db.Users.CountAsync(), "second initialization must not duplicate users");

        admin.PasswordHash = BCrypt.Net.BCrypt.HashPassword("admin123");
        var officer = new User { Email = "officer@exchange.test", FullName = "Legacy officer", Role = UserRole.Officer,
            PasswordHash = BCrypt.Net.BCrypt.HashPassword("officer123") };
        db.Users.Add(officer);
        await db.SaveChangesAsync();
        await ExpectThrowsAsync<InvalidOperationException>(() => DatabaseSeeder.CheckDemoPasswordsAsync(db, false, null),
            "production serving must refuse legacy demo passwords");
        await DatabaseSeeder.CheckDemoPasswordsAsync(db, true, privatePassword);
        await db.Entry(admin).ReloadAsync();
        await db.Entry(officer).ReloadAsync();
        Equal(true, BCrypt.Net.BCrypt.Verify(privatePassword, admin.PasswordHash), "legacy admin can log in privately");
        Equal(false, BCrypt.Net.BCrypt.Verify("officer123", officer.PasswordHash), "legacy officer demo login retired");
        await DatabaseSeeder.CheckDemoPasswordsAsync(db, true, null);
        await DatabaseSeeder.CheckDemoPasswordsAsync(db, false, null);
    }

    Console.WriteLine("PASS: initialize-fresh initializes only an empty target, seeds it once, and records identity");
}

static async Task CheckImportedTargetIsValidatedWithoutSeeding(string socketDirectory)
{
    const string databaseName = "managed_import";
    await CreateDatabaseAsync(socketDirectory, databaseName);
    var connectionString = DatabaseConnection(socketDirectory, databaseName);
    var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connectionString).Options;
    await using var db = new AppDbContext(options);
    await db.Database.EnsureCreatedAsync();
    await PaymentSchemaUpgrade.EnsureCreatedAsync(db);
    db.Users.Add(new User
    {
        FullName = "Imported Investor",
        Email = "imported@example.test",
        PasswordHash = "imported-hash",
        Role = UserRole.Investor
    });
    db.Stocks.Add(new Stock
    {
        Symbol = "IMPT",
        CompanyName = "Imported Company",
        Sector = "Energy",
        CurrentPrice = 10,
        PreviousClose = 9,
        TotalShares = 1000
    });
    await db.SaveChangesAsync();

    var settings = new ManagedDatabaseSettings(ManagedDatabaseMode.VerifyImport,
        Guid.Parse("d8bc211e-e4b1-42b0-9621-1596aac18ab7"), databaseName, connectionString, false, false);
    var lifecycle = new ManagedDatabaseLifecycle(db, settings);
    await lifecycle.VerifyImportAsync();
    await lifecycle.ValidateReadyAsync();
    Equal(1, await db.Users.CountAsync(), "verify-import must preserve imported users without seeding");
    Equal(1, await db.Stocks.CountAsync(), "verify-import must preserve imported stocks without seeding");
    Equal(0, await db.Users.CountAsync(user => user.IsBot), "verify-import must not add bot accounts");
    Equal(0, await db.Settings.CountAsync(), "verify-import must not add seeded settings");

    var wrongIdentity = new ManagedDatabaseLifecycle(db, settings with { ExpectedDatabaseId = Guid.NewGuid() });
    await ExpectThrowsAsync<InvalidOperationException>(() => wrongIdentity.ValidateReadyAsync(),
        "serve readiness must reject a database marked with another expected identity");
    await ExpectThrowsAsync<InvalidOperationException>(() => wrongIdentity.VerifyImportAsync(),
        "verify-import must not overwrite an existing identity marker");
    Console.WriteLine("PASS: verify-import validates and marks imported data without seeding or accepting a wrong identity");
}

static async Task CheckIncompleteImportIsRejectedWithoutMarking(string socketDirectory)
{
    const string databaseName = "managed_incomplete";
    await CreateDatabaseAsync(socketDirectory, databaseName);
    var connectionString = DatabaseConnection(socketDirectory, databaseName);
    var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connectionString).Options;
    await using var db = new AppDbContext(options);
    await db.Database.EnsureCreatedAsync();
    await db.Database.ExecuteSqlRawAsync("DROP TABLE \"PaymentAttempts\", \"PaymentSettlements\"");
    db.Users.Add(new User
    {
        FullName = "Imported Investor",
        Email = "incomplete@example.test",
        PasswordHash = "imported-hash",
        Role = UserRole.Investor
    });
    db.Stocks.Add(new Stock
    {
        Symbol = "INCM",
        CompanyName = "Incomplete Company",
        Sector = "Energy",
        CurrentPrice = 10,
        PreviousClose = 9,
        TotalShares = 1000
    });
    await db.SaveChangesAsync();

    var settings = new ManagedDatabaseSettings(ManagedDatabaseMode.VerifyImport,
        Guid.Parse("d8bc211e-e4b1-42b0-9621-1596aac18ab7"), databaseName, connectionString, false, false);
    var lifecycle = new ManagedDatabaseLifecycle(db, settings);
    await ExpectThrowsAsync<InvalidOperationException>(() => lifecycle.VerifyImportAsync(),
        "verify-import must reject a schema missing required payment tables");
    if (await HasIdentityMarkerAsync(connectionString))
        throw new Exception("verify-import wrote an identity marker before the schema validated");

    await ExpectThrowsAsync<InvalidOperationException>(() => lifecycle.ValidateReadyAsync(),
        "readiness must reject an incomplete schema");
    Console.WriteLine("PASS: incomplete imported schema is rejected without upgrade or identity marker");
}

static async Task CheckMissingExpansionSchemaIsRejectedWithoutMarking(string socketDirectory)
{
    const string databaseName = "managed_missing_expansion";
    var (connectionString, settings) = await CreatePopulatedImportAsync(socketDirectory, databaseName, """
        DROP TABLE "BankTransferRequests";
        DROP TABLE "StrategyParticipants";
        DROP TABLE "ExpansionIpos";
        DROP TABLE "ExpansionControls";
        ALTER TABLE "Orders" DROP COLUMN "StrategyParticipantId";
        """);
    var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connectionString).Options;
    await using var db = new AppDbContext(options);
    var lifecycle = new ManagedDatabaseLifecycle(db, settings);

    var importError = await CaptureThrowsAsync<InvalidOperationException>(() => lifecycle.VerifyImportAsync(),
        "verify-import must reject a pre-expansion schema");
    AssertContains("The managed database schema is incomplete: missing public.", importError.Message,
        "verify-import must identify a missing expansion model relation or column");
    if (await HasIdentityMarkerAsync(connectionString))
        throw new Exception("verify-import wrote an identity marker for a schema missing expansion relations");
    Console.WriteLine("PASS: verify-import rejects a schema without expansion tables and the strategy-participant order column");
}

static async Task CheckPartialExpansionSchemaIsRejectedWithoutMarking(string socketDirectory)
{
    const string databaseName = "managed_partial_expansion";
    var (connectionString, settings) = await CreatePopulatedImportAsync(socketDirectory, databaseName,
        "ALTER TABLE \"Orders\" DROP COLUMN \"StrategyParticipantId\"");
    var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connectionString).Options;
    await using var db = new AppDbContext(options);
    var lifecycle = new ManagedDatabaseLifecycle(db, settings);

    var importError = await CaptureThrowsAsync<InvalidOperationException>(() => lifecycle.VerifyImportAsync(),
        "verify-import must reject an incomplete expansion model column");
    AssertContains("public.Orders.StrategyParticipantId", importError.Message,
        "verify-import must identify the missing strategy participant order column");
    if (await HasIdentityMarkerAsync(connectionString))
        throw new Exception("verify-import wrote an identity marker before the expansion column validated");
    Console.WriteLine("PASS: verify-import validates Orders.StrategyParticipantId against the EF model");
}

static async Task CheckEmptyImportIsRejectedWithoutMarking(string socketDirectory)
{
    const string databaseName = "managed_empty";
    await CreateDatabaseAsync(socketDirectory, databaseName);
    var connectionString = DatabaseConnection(socketDirectory, databaseName);
    var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connectionString).Options;
    await using var db = new AppDbContext(options);
    await db.Database.EnsureCreatedAsync();
    await PaymentSchemaUpgrade.EnsureCreatedAsync(db);

    var settings = new ManagedDatabaseSettings(ManagedDatabaseMode.VerifyImport,
        Guid.Parse("d8bc211e-e4b1-42b0-9621-1596aac18ab7"), databaseName, connectionString, false, false);
    var lifecycle = new ManagedDatabaseLifecycle(db, settings);
    await ExpectThrowsAsync<InvalidOperationException>(() => lifecycle.VerifyImportAsync(),
        "verify-import must reject a structurally valid but empty target");
    if (await HasIdentityMarkerAsync(connectionString))
        throw new Exception("verify-import wrote an identity marker for an empty target");
    Console.WriteLine("PASS: empty imported database is rejected without identity marker");
}

static async Task CheckIncompatibleColumnTypeIsRejectedWithoutMarking(string socketDirectory)
{
    const string databaseName = "managed_wrongtype";
    await CreateDatabaseAsync(socketDirectory, databaseName);
    var connectionString = DatabaseConnection(socketDirectory, databaseName);
    var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connectionString).Options;
    await using var db = new AppDbContext(options);
    await db.Database.EnsureCreatedAsync();
    await PaymentSchemaUpgrade.EnsureCreatedAsync(db);
    db.Users.Add(new User
    {
        FullName = "Imported Investor",
        Email = "wrongtype@example.test",
        PasswordHash = "imported-hash",
        Role = UserRole.Investor
    });
    db.Stocks.Add(new Stock
    {
        Symbol = "TYPE",
        CompanyName = "Wrong Type Company",
        Sector = "Energy",
        CurrentPrice = 10,
        PreviousClose = 9,
        TotalShares = 1000
    });
    await db.SaveChangesAsync();
    await db.Database.ExecuteSqlRawAsync("ALTER TABLE \"Stocks\" ALTER COLUMN \"CurrentPrice\" TYPE text USING \"CurrentPrice\"::text");

    var settings = new ManagedDatabaseSettings(ManagedDatabaseMode.VerifyImport,
        Guid.Parse("d8bc211e-e4b1-42b0-9621-1596aac18ab7"), databaseName, connectionString, false, false);
    var lifecycle = new ManagedDatabaseLifecycle(db, settings);
    await ExpectThrowsAsync<InvalidOperationException>(() => lifecycle.VerifyImportAsync(),
        "verify-import must reject a column with an incompatible database type");
    if (await HasIdentityMarkerAsync(connectionString))
        throw new Exception("verify-import wrote an identity marker before the column types validated");
    Console.WriteLine("PASS: imported column type incompatibility is rejected without identity marker");
}

static async Task CheckMissingUniqueIndexIsRejectedWithoutMarking(string socketDirectory)
{
    const string databaseName = "managed_missingindex";
    await CreateDatabaseAsync(socketDirectory, databaseName);
    var connectionString = DatabaseConnection(socketDirectory, databaseName);
    var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connectionString).Options;
    await using var db = new AppDbContext(options);
    await db.Database.EnsureCreatedAsync();
    await PaymentSchemaUpgrade.EnsureCreatedAsync(db);
    db.Users.Add(new User
    {
        FullName = "Imported Investor",
        Email = "missingindex@example.test",
        PasswordHash = "imported-hash",
        Role = UserRole.Investor
    });
    db.Stocks.Add(new Stock
    {
        Symbol = "INDX",
        CompanyName = "Missing Index Company",
        Sector = "Energy",
        CurrentPrice = 10,
        PreviousClose = 9,
        TotalShares = 1000
    });
    await db.SaveChangesAsync();
    await db.Database.ExecuteSqlRawAsync("DROP INDEX \"IX_Stocks_Symbol\"");

    var settings = new ManagedDatabaseSettings(ManagedDatabaseMode.VerifyImport,
        Guid.Parse("d8bc211e-e4b1-42b0-9621-1596aac18ab7"), databaseName, connectionString, false, false);
    var lifecycle = new ManagedDatabaseLifecycle(db, settings);
    await ExpectThrowsAsync<InvalidOperationException>(() => lifecycle.VerifyImportAsync(),
        "verify-import must reject a schema missing a required unique index");
    if (await HasIdentityMarkerAsync(connectionString))
        throw new Exception("verify-import wrote an identity marker before the indexes validated");
    Console.WriteLine("PASS: missing required uniqueness is rejected without identity marker");
}

static async Task CheckAdditivePaymentTablesRemainCompatible(string socketDirectory)
{
    const string databaseName = "managed_additive_payments";
    var (connectionString, settings) = await CreatePopulatedImportAsync(socketDirectory, databaseName);
    var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connectionString).Options;
    await using var db = new AppDbContext(options);
    var lifecycle = new ManagedDatabaseLifecycle(db, settings);

    await lifecycle.VerifyImportAsync();
    await lifecycle.ValidateReadyAsync();
    Equal(1, await db.Users.CountAsync(), "additive payment import must preserve imported users");
    Equal(1, await db.Stocks.CountAsync(), "additive payment import must preserve imported stocks");
    Console.WriteLine("PASS: additive payment tables, their indexes, and owned sequences remain compatible");
}

static async Task CheckAdditiveExpansionSchemaRemainsCompatible(string socketDirectory)
{
    const string databaseName = "managed_additive_expansion";
    var (connectionString, settings) = await CreatePopulatedImportAsync(socketDirectory, databaseName, """
        DROP TABLE "BankTransferRequests";
        DROP TABLE "StrategyParticipants";
        DROP TABLE "ExpansionIpos";
        DROP TABLE "ExpansionControls";
        ALTER TABLE "Orders" DROP COLUMN "StrategyParticipantId";
        """);
    var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connectionString).Options;
    await using var db = new AppDbContext(options);
    await BotExpansionSchemaUpgrade.EnsureCreatedAsync(db);
    var lifecycle = new ManagedDatabaseLifecycle(db, settings);

    await lifecycle.VerifyImportAsync();
    await lifecycle.ValidateReadyAsync();
    Equal(1, await db.Users.CountAsync(), "additive expansion import must preserve imported users");
    Equal(1, await db.Stocks.CountAsync(), "additive expansion import must preserve imported stocks");
    Console.WriteLine("PASS: actual additive expansion schema validates without changing imported data");
}

static async Task CheckUnexpectedRelationIsRejectedByImportAndReadiness(string socketDirectory)
{
    const string databaseName = "managed_extra_relation_import";
    const string viewSql = "CREATE VIEW \"UnexpectedManagedView\" AS SELECT \"Id\" FROM \"Stocks\"";
    var (connectionString, settings) = await CreatePopulatedImportAsync(socketDirectory, databaseName, viewSql);
    var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connectionString).Options;
    await using var db = new AppDbContext(options);
    var lifecycle = new ManagedDatabaseLifecycle(db, settings);

    var importError = await CaptureThrowsAsync<InvalidOperationException>(() => lifecycle.VerifyImportAsync(),
        "verify-import must reject an unexpected user relation");
    AssertContains("public.UnexpectedManagedView", importError.Message,
        "verify-import must identify the unexpected user relation");
    if (await HasIdentityMarkerAsync(connectionString))
        throw new Exception("verify-import wrote an identity marker for a schema with an unexpected relation");

    const string readinessDatabaseName = "managed_extra_relation_ready";
    var (readinessConnection, readinessSettings) = await CreatePopulatedImportAsync(socketDirectory, readinessDatabaseName);
    var readinessOptions = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(readinessConnection).Options;
    await using var readinessDb = new AppDbContext(readinessOptions);
    var readinessLifecycle = new ManagedDatabaseLifecycle(readinessDb, readinessSettings);
    await readinessLifecycle.VerifyImportAsync();
    await readinessDb.Database.ExecuteSqlRawAsync(viewSql);

    var readinessError = await CaptureThrowsAsync<InvalidOperationException>(() => readinessLifecycle.ValidateReadyAsync(),
        "readiness must reject an unexpected user relation");
    AssertContains("public.UnexpectedManagedView", readinessError.Message,
        "readiness must identify the unexpected user relation");
    Console.WriteLine("PASS: unexpected imported relation is rejected by import and readiness");
}

static async Task CheckUnexpectedTableIsRejectedByImportAndReadiness(string socketDirectory)
{
    const string databaseName = "managed_extra_table_import";
    const string tableSql = "CREATE TABLE \"UnexpectedManagedTable\" (\"Id\" integer PRIMARY KEY)";
    var (connectionString, settings) = await CreatePopulatedImportAsync(socketDirectory, databaseName, tableSql);
    var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connectionString).Options;
    await using var db = new AppDbContext(options);
    var lifecycle = new ManagedDatabaseLifecycle(db, settings);

    var importError = await CaptureThrowsAsync<InvalidOperationException>(() => lifecycle.VerifyImportAsync(),
        "verify-import must reject an unexpected user table");
    AssertContains("public.UnexpectedManagedTable", importError.Message,
        "verify-import must identify the unexpected user table");
    if (await HasIdentityMarkerAsync(connectionString))
        throw new Exception("verify-import wrote an identity marker for a schema with an unexpected table");

    const string readinessDatabaseName = "managed_extra_table_ready";
    var (readinessConnection, readinessSettings) = await CreatePopulatedImportAsync(socketDirectory, readinessDatabaseName);
    var readinessOptions = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(readinessConnection).Options;
    await using var readinessDb = new AppDbContext(readinessOptions);
    var readinessLifecycle = new ManagedDatabaseLifecycle(readinessDb, readinessSettings);
    await readinessLifecycle.VerifyImportAsync();
    await readinessDb.Database.ExecuteSqlRawAsync(tableSql);

    var readinessError = await CaptureThrowsAsync<InvalidOperationException>(() => readinessLifecycle.ValidateReadyAsync(),
        "readiness must reject an unexpected user table");
    AssertContains("public.UnexpectedManagedTable", readinessError.Message,
        "readiness must identify the unexpected user table");
    Console.WriteLine("PASS: unexpected imported table is rejected by import and readiness");
}

static async Task CheckUnexpectedColumnIsRejectedByImportAndReadiness(string socketDirectory)
{
    const string databaseName = "managed_extra_column_import";
    const string columnSql = "ALTER TABLE \"Stocks\" ADD COLUMN \"UnexpectedImportedColumn\" text";
    var (connectionString, settings) = await CreatePopulatedImportAsync(socketDirectory, databaseName, columnSql);
    var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connectionString).Options;
    await using var db = new AppDbContext(options);
    var lifecycle = new ManagedDatabaseLifecycle(db, settings);

    var importError = await CaptureThrowsAsync<InvalidOperationException>(() => lifecycle.VerifyImportAsync(),
        "verify-import must reject an unexpected user column");
    AssertContains("public.Stocks.UnexpectedImportedColumn", importError.Message,
        "verify-import must identify the unexpected user column");
    if (await HasIdentityMarkerAsync(connectionString))
        throw new Exception("verify-import wrote an identity marker for a schema with an unexpected column");

    const string readinessDatabaseName = "managed_extra_column_ready";
    var (readinessConnection, readinessSettings) = await CreatePopulatedImportAsync(socketDirectory, readinessDatabaseName);
    var readinessOptions = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(readinessConnection).Options;
    await using var readinessDb = new AppDbContext(readinessOptions);
    var readinessLifecycle = new ManagedDatabaseLifecycle(readinessDb, readinessSettings);
    await readinessLifecycle.VerifyImportAsync();
    await readinessDb.Database.ExecuteSqlRawAsync(columnSql);

    var readinessError = await CaptureThrowsAsync<InvalidOperationException>(() => readinessLifecycle.ValidateReadyAsync(),
        "readiness must reject an unexpected user column");
    AssertContains("public.Stocks.UnexpectedImportedColumn", readinessError.Message,
        "readiness must identify the unexpected user column");
    Console.WriteLine("PASS: unexpected imported column is rejected by import and readiness");
}

static async Task<(string ConnectionString, ManagedDatabaseSettings Settings)> CreatePopulatedImportAsync(
    string socketDirectory, string databaseName, string? additionalSql = null)
{
    await CreateDatabaseAsync(socketDirectory, databaseName);
    var connectionString = DatabaseConnection(socketDirectory, databaseName);
    var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connectionString).Options;
    await using (var db = new AppDbContext(options))
    {
        await db.Database.EnsureCreatedAsync();
        await db.Database.ExecuteSqlRawAsync("DROP TABLE \"PaymentSettlements\", \"PaymentAttempts\"");
        await PaymentSchemaUpgrade.EnsureCreatedAsync(db);
        db.Users.Add(new User
        {
            FullName = "Imported Investor",
            Email = $"{databaseName}@example.test",
            PasswordHash = "imported-hash",
            Role = UserRole.Investor
        });
        db.Stocks.Add(new Stock
        {
            Symbol = databaseName.Replace("managed_", "").ToUpperInvariant(),
            CompanyName = "Imported Company",
            Sector = "Energy",
            CurrentPrice = 10,
            PreviousClose = 9,
            TotalShares = 1000
        });
        await db.SaveChangesAsync();
        if (additionalSql is not null)
            await db.Database.ExecuteSqlRawAsync(additionalSql);
    }

    return (connectionString, new ManagedDatabaseSettings(ManagedDatabaseMode.VerifyImport,
        Guid.Parse("d8bc211e-e4b1-42b0-9621-1596aac18ab7"), databaseName, connectionString, false, false));
}

static async Task<bool> HasIdentityMarkerAsync(string connectionString)
{
    await using var connection = new NpgsqlConnection(connectionString);
    await connection.OpenAsync();
    await using var command = connection.CreateCommand();
    command.CommandText = "SELECT to_regclass('public.\"ManagedDatabaseIdentity\"') IS NOT NULL";
    return (bool)(await command.ExecuteScalarAsync() ?? false);
}

static async Task CreateDatabaseAsync(string socketDirectory, string databaseName)
{
    await using var connection = new NpgsqlConnection(DatabaseConnection(socketDirectory, "postgres"));
    await connection.OpenAsync();
    await using var command = connection.CreateCommand();
    command.CommandText = $"CREATE DATABASE \"{databaseName}\"";
    await command.ExecuteNonQueryAsync();
}

static string DatabaseConnection(string socketDirectory, string databaseName) =>
    new NpgsqlConnectionStringBuilder
    {
        Host = socketDirectory,
        Username = "managed_test",
        Database = databaseName,
        Pooling = false,
        Timeout = 3,
        CommandTimeout = 5
    }.ConnectionString;

static void Equal<T>(T expected, T actual, string field)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new Exception($"{field}: expected {expected}, got {actual}");
}

static void ExpectThrows<TException>(Action action, string message) where TException : Exception
{
    try
    {
        action();
    }
    catch (TException)
    {
        return;
    }

    throw new Exception(message);
}

static async Task ExpectThrowsAsync<TException>(Func<Task> action, string message) where TException : Exception
{
    try
    {
        await action();
    }
    catch (TException)
    {
        return;
    }

    throw new Exception(message);
}

static async Task<TException> CaptureThrowsAsync<TException>(Func<Task> action, string message)
    where TException : Exception
{
    try
    {
        await action();
    }
    catch (TException exception)
    {
        return exception;
    }

    throw new Exception(message);
}

static void AssertContains(string expected, string actual, string message)
{
    if (!actual.Contains(expected, StringComparison.Ordinal))
        throw new Exception($"{message}: expected '{expected}' in '{actual}'");
}
