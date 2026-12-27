using System.Data;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using StockExchange.Infrastructure;

namespace StockExchange.Api.ManagedCompose;

/// <summary>Implements the one-shot init/import and read-only serving checks for a managed database.</summary>
public sealed class ManagedDatabaseLifecycle(AppDbContext db, ManagedDatabaseSettings settings)
{
    private const string IdentityTableSql = "public.\"ManagedDatabaseIdentity\"";
    private const string InitializeLockSql = "SELECT pg_advisory_xact_lock(1868787567, hashtext(current_database()))";

    public async Task InitializeFreshAsync(string? adminPassword, CancellationToken cancellationToken = default)
    {
        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            await db.Database.ExecuteSqlRawAsync(InitializeLockSql, cancellationToken);
            await ValidateDatabaseNameAsync(cancellationToken);

            var existingRelations = await ReadInt64Async("""
                SELECT count(*)
                FROM pg_class c
                JOIN pg_namespace n ON n.oid = c.relnamespace
                WHERE n.nspname <> 'information_schema'
                  AND n.nspname NOT LIKE 'pg_%'
                  AND c.relkind IN ('r', 'p', 'v', 'm', 'S', 'f')
                """, cancellationToken);
            if (existingRelations != 0)
                throw new InvalidOperationException("initialize-fresh requires a database with no user relations.");

            if (!await db.Database.EnsureCreatedAsync(cancellationToken))
                throw new InvalidOperationException("initialize-fresh could not create the application schema in an empty database.");
            await PaymentSchemaUpgrade.EnsureCreatedAsync(db, cancellationToken);
            await BotExpansionSchemaUpgrade.EnsureCreatedAsync(db, cancellationToken);
            await DatabaseSeeder.SeedAsync(db, development: false, adminPassword);
            await ValidateSchemaAsync(cancellationToken);
            await ValidateMaterialDataAsync(cancellationToken);
            await CreateIdentityMarkerAsync(cancellationToken);
            await InsertIdentityMarkerAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    public async Task VerifyImportAsync(CancellationToken cancellationToken = default)
    {
        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            await db.Database.ExecuteSqlRawAsync(InitializeLockSql, cancellationToken);
            await ValidateDatabaseNameAsync(cancellationToken);
            await ValidateSchemaAsync(cancellationToken);
            await ValidateMaterialDataAsync(cancellationToken);

            if (await IdentityMarkerExistsAsync(cancellationToken))
            {
                await ValidateIdentityMarkerAsync(cancellationToken);
            }
            else
            {
                await CreateIdentityMarkerAsync(cancellationToken);
                await InsertIdentityMarkerAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    /// <summary>Checks identity, complete model schema and material data without changing the database.</summary>
    public async Task ValidateReadyAsync(CancellationToken cancellationToken = default)
    {
        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await ValidateDatabaseNameAsync(cancellationToken);
            await ValidateSchemaAsync(cancellationToken);
            await ValidateMaterialDataAsync(cancellationToken);
            if (!await IdentityMarkerExistsAsync(cancellationToken))
                throw new InvalidOperationException("The managed database identity marker is missing.");
            await ValidateIdentityMarkerAsync(cancellationToken);
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    public static async Task WaitForDatabaseAsync(AppDbContext db, TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        if (timeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(timeout));
        var stopwatch = Stopwatch.StartNew();
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout);

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (await db.Database.CanConnectAsync(timeoutSource.Token)) return;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException($"Database did not become available within {timeout}.");
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                // The next attempt is bounded by the overall startup deadline.
            }

            if (stopwatch.Elapsed >= timeout)
                throw new TimeoutException($"Database did not become available within {timeout}.");
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(1), timeoutSource.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException($"Database did not become available within {timeout}.");
            }
        }
    }

    private async Task ValidateDatabaseNameAsync(CancellationToken cancellationToken)
    {
        var actualName = await ReadStringAsync("SELECT current_database()", cancellationToken);
        if (!string.Equals(actualName, settings.ExpectedDatabaseName, StringComparison.Ordinal))
            throw new InvalidOperationException("The connected database name does not match the expected managed database name.");
    }

    private async Task ValidateSchemaAsync(CancellationToken cancellationToken)
    {
        var actualColumns = new Dictionary<(string Schema, string Table, string Column), ColumnType>();
        await using (var command = CreateCommand("""
            SELECT table_schema, table_name, column_name, data_type,
                   character_maximum_length, numeric_precision, numeric_scale, datetime_precision, is_nullable
            FROM information_schema.columns
            WHERE table_schema <> 'information_schema'
              AND table_schema NOT LIKE 'pg_%'
            """))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                actualColumns.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2)),
                    new ColumnType(reader.GetString(3), ReadNullableInt64(reader, 4), ReadNullableInt64(reader, 5),
                        ReadNullableInt64(reader, 6), ReadNullableInt64(reader, 7),
                        string.Equals(reader.GetString(8), "YES", StringComparison.OrdinalIgnoreCase)));
            }
        }

        var allowedColumns = GetAllowedColumns();
        var identityTableExists = actualColumns.Keys.Any(column => column.Schema == "public" && column.Table == "ManagedDatabaseIdentity");
        await ValidateUnexpectedRelationsAsync(allowedColumns.Keys.ToHashSet(), identityTableExists, cancellationToken);
        foreach (var actualColumn in actualColumns.Keys)
        {
            if (!allowedColumns.TryGetValue((actualColumn.Schema, actualColumn.Table), out var columns) ||
                !columns.Contains(actualColumn.Column))
                throw new InvalidOperationException($"The managed database schema contains an unexpected column: {actualColumn.Schema}.{actualColumn.Table}.{actualColumn.Column}.");
        }

        foreach (var entity in db.Model.GetEntityTypes())
        {
            var tableName = entity.GetTableName();
            if (tableName is null) continue;
            var storeObject = StoreObjectIdentifier.Table(tableName, entity.GetSchema());
            var schemaName = entity.GetSchema() ?? "public";
            foreach (var property in entity.GetProperties())
            {
                var columnName = property.GetColumnName(storeObject);
                if (columnName is null) continue;
                if (!actualColumns.TryGetValue((schemaName, tableName, columnName), out var actualType))
                    throw new InvalidOperationException($"The managed database schema is incomplete: missing {schemaName}.{tableName}.{columnName}.");
                var expectedType = property.GetRelationalTypeMapping().StoreType;
                if (!IsCompatibleType(expectedType, actualType) || actualType.IsNullable != property.IsNullable)
                    throw new InvalidOperationException($"The managed database schema has an incompatible type or nullability for {schemaName}.{tableName}.{columnName}.");
            }
        }
        await ValidateUniqueIndexesAsync(cancellationToken);

        if (actualColumns.Keys.Any(column => column.Schema == "public" && column.Table == "ManagedDatabaseIdentity"))
        {
            foreach (var (columnName, expected) in IdentityColumnTypes)
            {
                if (!actualColumns.TryGetValue(("public", "ManagedDatabaseIdentity", columnName), out var actualType))
                    throw new InvalidOperationException($"The managed database schema is incomplete: missing public.ManagedDatabaseIdentity.{columnName}.");
                if (!IsCompatibleType(expected.StoreType, actualType) || actualType.IsNullable != expected.IsNullable)
                    throw new InvalidOperationException($"The managed database schema has an incompatible type or nullability for public.ManagedDatabaseIdentity.{columnName}.");
            }
        }
    }

    private static readonly IReadOnlyDictionary<(string Schema, string Table), string[]> ExplicitSchemaColumns =
        new Dictionary<(string Schema, string Table), string[]>
        {
            [("public", "PaymentAttempts")] =
            ["Id", "UserId", "Provider", "OrderId", "ProviderReference", "ProviderTransactionId", "AmountPaisa",
                "Status", "StatusCheckCount", "CreatedAt", "UpdatedAt", "LastCheckedAt"],
            [("public", "PaymentSettlements")] =
            ["Id", "PaymentAttemptId", "UserId", "Provider", "ProviderTransactionId", "SettledAt"],
            [("public", "ManagedDatabaseIdentity")] = ["SingletonId", "DatabaseId", "DatabaseName", "CreatedAt"]
        };

    private static readonly IReadOnlyDictionary<string, (string StoreType, bool IsNullable)> IdentityColumnTypes =
        new Dictionary<string, (string StoreType, bool IsNullable)>
        {
            ["SingletonId"] = ("smallint", false),
            ["DatabaseId"] = ("uuid", false),
            ["DatabaseName"] = ("text", false),
            ["CreatedAt"] = ("timestamp with time zone", false)
        };

    private Dictionary<(string Schema, string Table), HashSet<string>> GetAllowedColumns()
    {
        var result = new Dictionary<(string Schema, string Table), HashSet<string>>();
        foreach (var entity in db.Model.GetEntityTypes())
        {
            var tableName = entity.GetTableName();
            if (tableName is null) continue;
            var storeObject = StoreObjectIdentifier.Table(tableName, entity.GetSchema());
            var key = (entity.GetSchema() ?? "public", tableName);
            if (!result.TryGetValue(key, out var columns))
                result.Add(key, columns = []);
            foreach (var property in entity.GetProperties())
                if (property.GetColumnName(storeObject) is { } columnName)
                    columns.Add(columnName);
        }

        foreach (var (table, explicitColumns) in ExplicitSchemaColumns)
        {
            if (!result.TryGetValue(table, out var columns))
                result.Add(table, columns = []);
            columns.UnionWith(explicitColumns);
        }
        return result;
    }

    private async Task ValidateUnexpectedRelationsAsync(HashSet<(string Schema, string Table)> allowedTables,
        bool identityTableExists, CancellationToken cancellationToken)
    {
        await using (var command = CreateCommand("""
            SELECT n.nspname, c.relname, c.relkind
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname <> 'information_schema'
              AND n.nspname NOT LIKE 'pg_%'
            """))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                var schemaName = reader.GetString(0);
                var relationName = reader.GetString(1);
                var relationKind = Convert.ToChar(reader.GetValue(2), System.Globalization.CultureInfo.InvariantCulture);
                if (relationKind == 'r')
                {
                    if (!allowedTables.Contains((schemaName, relationName)))
                        throw new InvalidOperationException($"The managed database schema contains an unexpected relation: {schemaName}.{relationName}.");
                }
                else if (relationKind is not ('i' or 'I' or 'S'))
                {
                    throw new InvalidOperationException($"The managed database schema contains an unexpected relation: {schemaName}.{relationName}.");
                }
            }
        }

        await ValidateIndexesBelongToModelAsync(identityTableExists, cancellationToken);
        await ValidateSequencesBelongToModelAsync(cancellationToken);
    }

    private async Task ValidateIndexesBelongToModelAsync(bool identityTableExists, CancellationToken cancellationToken)
    {
        var expectedIndexes = new HashSet<IndexShape>();
        foreach (var entity in db.Model.GetEntityTypes())
        {
            var tableName = entity.GetTableName();
            if (tableName is null) continue;
            var schemaName = entity.GetSchema() ?? "public";
            var storeObject = StoreObjectIdentifier.Table(tableName, entity.GetSchema());
            if (entity.FindPrimaryKey() is { } primaryKey)
                expectedIndexes.Add(CreateIndexShape(schemaName, tableName, true, true, primaryKey.Properties, storeObject));
            foreach (var index in entity.GetIndexes())
                expectedIndexes.Add(CreateIndexShape(schemaName, tableName, index.IsUnique, false, index.Properties, storeObject));
        }
        expectedIndexes.Add(new IndexShape("public", "ManagedDatabaseIdentity", true, true, "SingletonId"));
        expectedIndexes.Add(new IndexShape("public", "ManagedDatabaseIdentity", true, false, "DatabaseId"));

        await using var command = CreateCommand("""
            SELECT index_namespace.nspname, index_relation.relname, table_namespace.nspname, table_relation.relname,
                   index_data.indisunique, index_data.indisprimary, index_data.indpred IS NOT NULL,
                   index_data.indexprs IS NOT NULL,
                   string_agg(coalesce(attribute.attname, '<expression>'), chr(31) ORDER BY key_column.ordinality)
            FROM pg_index index_data
            JOIN pg_class index_relation ON index_relation.oid = index_data.indexrelid
            JOIN pg_namespace index_namespace ON index_namespace.oid = index_relation.relnamespace
            JOIN pg_class table_relation ON table_relation.oid = index_data.indrelid
            JOIN pg_namespace table_namespace ON table_namespace.oid = table_relation.relnamespace
            JOIN LATERAL unnest(index_data.indkey) WITH ORDINALITY AS key_column(attnum, ordinality)
              ON key_column.ordinality <= index_data.indnkeyatts
            LEFT JOIN pg_attribute attribute ON attribute.attrelid = table_relation.oid AND attribute.attnum = key_column.attnum
            WHERE index_namespace.nspname <> 'information_schema'
              AND index_namespace.nspname NOT LIKE 'pg_%'
            GROUP BY index_namespace.nspname, index_relation.relname, table_namespace.nspname,
                     table_relation.relname, index_data.indisunique, index_data.indisprimary,
                     index_data.indpred IS NOT NULL, index_data.indexprs IS NOT NULL
            """);
        var actualIndexes = new HashSet<IndexShape>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                var indexSchema = reader.GetString(0);
                var indexName = reader.GetString(1);
                var tableSchema = reader.GetString(2);
                var tableName = reader.GetString(3);
                if (indexSchema != tableSchema || reader.GetBoolean(6) || reader.GetBoolean(7))
                    throw new InvalidOperationException($"The managed database schema contains an unexpected relation: {indexSchema}.{indexName}.");

                var actual = new IndexShape(tableSchema, tableName, reader.GetBoolean(4), reader.GetBoolean(5), reader.GetString(8));
                if (!expectedIndexes.Remove(actual))
                    throw new InvalidOperationException($"The managed database schema contains an unexpected relation: {indexSchema}.{indexName}.");
                actualIndexes.Add(actual);
            }
        }

        if (identityTableExists)
        {
            foreach (var identityIndex in new[]
                     {
                         new IndexShape("public", "ManagedDatabaseIdentity", true, true, "SingletonId"),
                         new IndexShape("public", "ManagedDatabaseIdentity", true, false, "DatabaseId")
                     })
                if (!actualIndexes.Contains(identityIndex))
                    throw new InvalidOperationException($"The managed database schema is missing a required index on public.ManagedDatabaseIdentity ({identityIndex.Columns}).");
        }
    }

    private async Task ValidateSequencesBelongToModelAsync(CancellationToken cancellationToken)
    {
        var generatedColumns = new HashSet<(string Schema, string Table, string Column)>();
        foreach (var entity in db.Model.GetEntityTypes())
        {
            var tableName = entity.GetTableName();
            if (tableName is null) continue;
            var storeObject = StoreObjectIdentifier.Table(tableName, entity.GetSchema());
            foreach (var property in entity.GetProperties().Where(property => property.ValueGenerated == ValueGenerated.OnAdd))
                if (property.GetColumnName(storeObject) is { } columnName)
                    generatedColumns.Add((entity.GetSchema() ?? "public", tableName, columnName));
        }
        generatedColumns.Add(("public", "PaymentAttempts", "Id"));
        generatedColumns.Add(("public", "PaymentSettlements", "Id"));

        var seenOwners = new HashSet<(string Schema, string Table, string Column)>();
        await using var command = CreateCommand("""
            SELECT sequence_namespace.nspname, sequence_relation.relname,
                   table_namespace.nspname, table_relation.relname, table_column.attname
            FROM pg_class sequence_relation
            JOIN pg_namespace sequence_namespace ON sequence_namespace.oid = sequence_relation.relnamespace
            LEFT JOIN pg_depend ownership ON ownership.classid = 'pg_class'::regclass
                AND ownership.objid = sequence_relation.oid
                AND ownership.refclassid = 'pg_class'::regclass
                AND ownership.deptype IN ('a', 'i')
            LEFT JOIN pg_class table_relation ON table_relation.oid = ownership.refobjid
            LEFT JOIN pg_namespace table_namespace ON table_namespace.oid = table_relation.relnamespace
            LEFT JOIN pg_attribute table_column ON table_column.attrelid = table_relation.oid
                AND table_column.attnum = ownership.refobjsubid
            WHERE sequence_relation.relkind = 'S'
              AND sequence_namespace.nspname <> 'information_schema'
              AND sequence_namespace.nspname NOT LIKE 'pg_%'
            """);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var sequenceSchema = reader.GetString(0);
            var sequenceName = reader.GetString(1);
            (string Schema, string Table, string Column) owner;
            if (reader.IsDBNull(2) || reader.IsDBNull(3) || reader.IsDBNull(4))
                owner = ("", "", "");
            else
                owner = (reader.GetString(2), reader.GetString(3), reader.GetString(4));
            if (sequenceSchema != owner.Schema || !generatedColumns.Contains(owner) || !seenOwners.Add(owner))
                throw new InvalidOperationException($"The managed database schema contains an unexpected relation: {sequenceSchema}.{sequenceName}.");
        }
    }

    private sealed record IndexShape(string Schema, string Table, bool IsUnique, bool IsPrimary, string Columns);

    private async Task ValidateUniqueIndexesAsync(CancellationToken cancellationToken)
    {
        var actualIndexes = new HashSet<IndexShape>();
        await using (var command = CreateCommand("""
            SELECT n.nspname, t.relname, x.indisunique, x.indisprimary,
                   string_agg(a.attname, chr(31) ORDER BY k.ordinality)
            FROM pg_index x
            JOIN pg_class t ON t.oid = x.indrelid
            JOIN pg_namespace n ON n.oid = t.relnamespace
            JOIN LATERAL unnest(x.indkey) WITH ORDINALITY AS k(attnum, ordinality) ON true
            JOIN pg_attribute a ON a.attrelid = t.oid AND a.attnum = k.attnum
            WHERE x.indisunique
              AND n.nspname <> 'information_schema'
              AND n.nspname NOT LIKE 'pg_%'
              AND x.indpred IS NULL
              AND k.ordinality <= x.indnkeyatts
            GROUP BY n.nspname, t.relname, x.indexrelid, x.indisunique, x.indisprimary
            """))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
                actualIndexes.Add(new IndexShape(reader.GetString(0), reader.GetString(1), reader.GetBoolean(2),
                    reader.GetBoolean(3), reader.GetString(4)));
        }

        foreach (var entity in db.Model.GetEntityTypes())
        {
            var tableName = entity.GetTableName();
            if (tableName is null) continue;
            var schemaName = entity.GetSchema() ?? "public";
            var storeObject = StoreObjectIdentifier.Table(tableName, entity.GetSchema());
            if (entity.FindPrimaryKey() is { } primaryKey &&
                !actualIndexes.Contains(CreateIndexShape(schemaName, tableName, true, true, primaryKey.Properties, storeObject)))
                throw new InvalidOperationException($"The managed database schema is missing the primary key for {schemaName}.{tableName}.");

            foreach (var index in entity.GetIndexes().Where(index => index.IsUnique))
            {
                var expected = CreateIndexShape(schemaName, tableName, true, false, index.Properties, storeObject);
                if (!actualIndexes.Contains(expected))
                {
                    var found = string.Join("; ", actualIndexes.Where(foundIndex => foundIndex.Schema == schemaName && foundIndex.Table == tableName)
                        .Select(foundIndex => $"unique={foundIndex.IsUnique}, primary={foundIndex.IsPrimary}, columns={foundIndex.Columns.Replace('\u001f', ',')}"));
                    throw new InvalidOperationException($"The managed database schema is missing a required unique index on {schemaName}.{tableName} ({expected.Columns.Replace('\u001f', ',')}); found: {found}.");
                }
            }
        }
    }

    private static IndexShape CreateIndexShape(string schemaName, string tableName, bool unique, bool primary,
        IReadOnlyList<IProperty> properties, StoreObjectIdentifier storeObject)
    {
        var columns = properties.Select(property => property.GetColumnName(storeObject)
            ?? throw new InvalidOperationException("The managed database model contains an unmapped index column."));
        return new IndexShape(schemaName, tableName, unique, primary, string.Join('\u001f', columns));
    }

    private sealed record ColumnType(string DataType, long? CharacterLength, long? NumericPrecision,
        long? NumericScale, long? DateTimePrecision, bool IsNullable);

    private static long? ReadNullableInt64(System.Data.Common.DbDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : Convert.ToInt64(reader.GetValue(ordinal), System.Globalization.CultureInfo.InvariantCulture);

    private static bool IsCompatibleType(string expectedStoreType, ColumnType actual)
    {
        var parenthesis = expectedStoreType.IndexOf('(');
        var expectedBase = parenthesis < 0 ? expectedStoreType : expectedStoreType[..parenthesis];
        if (!string.Equals(expectedBase.Trim(), actual.DataType, StringComparison.OrdinalIgnoreCase)) return false;
        if (parenthesis < 0)
            return !string.Equals(expectedBase, "timestamp with time zone", StringComparison.OrdinalIgnoreCase) ||
                   actual.DateTimePrecision >= 6;

        var closingParenthesis = expectedStoreType.LastIndexOf(')');
        if (closingParenthesis <= parenthesis) return false;
        var expectedArguments = expectedStoreType[(parenthesis + 1)..closingParenthesis]
            .Split(',', StringSplitOptions.TrimEntries);
        if (string.Equals(expectedBase, "character varying", StringComparison.OrdinalIgnoreCase))
            return expectedArguments.Length == 1 && long.TryParse(expectedArguments[0], out var expectedLength) &&
                   actual.CharacterLength >= expectedLength;
        if (string.Equals(expectedBase, "numeric", StringComparison.OrdinalIgnoreCase))
            return expectedArguments.Length == 2 && long.TryParse(expectedArguments[0], out var expectedPrecision) &&
                   long.TryParse(expectedArguments[1], out var expectedScale) &&
                   actual.NumericPrecision - actual.NumericScale >= expectedPrecision - expectedScale &&
                   actual.NumericScale >= expectedScale;
        if (string.Equals(expectedBase, "timestamp with time zone", StringComparison.OrdinalIgnoreCase))
            return expectedArguments.Length == 1 && long.TryParse(expectedArguments[0], out var expectedDateTimePrecision) &&
                   actual.DateTimePrecision >= expectedDateTimePrecision;
        return false;
    }

    private async Task ValidateMaterialDataAsync(CancellationToken cancellationToken)
    {
        if (!await db.Users.AnyAsync(cancellationToken) || !await db.Stocks.AnyAsync(cancellationToken))
            throw new InvalidOperationException("The managed database is empty or missing required users or stocks.");
    }

    private async Task<bool> IdentityMarkerExistsAsync(CancellationToken cancellationToken) =>
        await ReadBooleanAsync("SELECT to_regclass('public.\"ManagedDatabaseIdentity\"') IS NOT NULL", cancellationToken);

    private async Task ValidateIdentityMarkerAsync(CancellationToken cancellationToken)
    {
        await using var command = CreateCommand($"SELECT \"SingletonId\", \"DatabaseId\", \"DatabaseName\" FROM {IdentityTableSql}");
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
            throw new InvalidOperationException("The managed database identity marker has no identity row.");

        var singletonId = reader.GetInt16(0);
        var databaseId = reader.GetGuid(1);
        var databaseName = reader.GetString(2);
        if (await reader.ReadAsync(cancellationToken))
            throw new InvalidOperationException("The managed database identity marker has multiple rows.");
        if (singletonId != 1 || databaseId != settings.ExpectedDatabaseId ||
            !string.Equals(databaseName, settings.ExpectedDatabaseName, StringComparison.Ordinal))
            throw new InvalidOperationException("The managed database identity does not match the expected target.");
    }

    private async Task CreateIdentityMarkerAsync(CancellationToken cancellationToken)
    {
        await db.Database.ExecuteSqlRawAsync($"""
            CREATE TABLE IF NOT EXISTS {IdentityTableSql} (
                "SingletonId" smallint PRIMARY KEY CHECK ("SingletonId" = 1),
                "DatabaseId" uuid NOT NULL UNIQUE,
                "DatabaseName" text NOT NULL,
                "CreatedAt" timestamp with time zone NOT NULL DEFAULT now()
            )
            """, cancellationToken);
    }

    private async Task InsertIdentityMarkerAsync(CancellationToken cancellationToken)
    {
        await using var command = CreateCommand($"""
            INSERT INTO {IdentityTableSql} ("SingletonId", "DatabaseId", "DatabaseName")
            VALUES (1, @database_id, @database_name)
            """);
        AddParameter(command, "database_id", DbType.Guid, settings.ExpectedDatabaseId);
        AddParameter(command, "database_name", DbType.String, settings.ExpectedDatabaseName);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private async Task<string> ReadStringAsync(string sql, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(sql);
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return result as string ?? throw new InvalidOperationException("The database did not return its identity.");
    }

    private async Task<bool> ReadBooleanAsync(string sql, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(sql);
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return result is true;
    }

    private async Task<long> ReadInt64Async(string sql, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(sql);
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return Convert.ToInt64(result, System.Globalization.CultureInfo.InvariantCulture);
    }

    private System.Data.Common.DbCommand CreateCommand(string sql)
    {
        var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = sql;
        if (db.Database.CurrentTransaction is { } transaction)
            command.Transaction = transaction.GetDbTransaction();
        return command;
    }

    private static void AddParameter(System.Data.Common.DbCommand command, string name, DbType type, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = type;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}
