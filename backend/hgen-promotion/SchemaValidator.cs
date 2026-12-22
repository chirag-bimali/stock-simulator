using Npgsql;
using NpgsqlTypes;

namespace StockExchange.HgenPromotion;

internal static class SchemaValidator
{
    private static readonly Dictionary<string, Dictionary<string, string[]>> Expected = BuildExpected();

    private static Dictionary<string, Dictionary<string, string[]>> BuildExpected()
    {
        static string[] T(params string[] names) => names;

        return new Dictionary<string, Dictionary<string, string[]>>(StringComparer.Ordinal)
        {
            ["Users"] = new(StringComparer.Ordinal)
            {
                ["Id"] = T("int4"), ["FullName"] = T("text"), ["Email"] = T("text"),
                ["PasswordHash"] = T("text"), ["Role"] = T("int4"), ["IsBot"] = T("bool"),
                ["BotStyle"] = T("text"), ["WalletBalance"] = T("numeric"),
                ["JoinedAt"] = T("timestamptz")
            },
            ["Stocks"] = new(StringComparer.Ordinal)
            {
                ["Id"] = T("int4"), ["Symbol"] = T("text"), ["CompanyName"] = T("text"),
                ["Sector"] = T("text"), ["CurrentPrice"] = T("numeric"), ["PreviousClose"] = T("numeric"),
                ["TotalShares"] = T("int8"), ["IsActive"] = T("bool"), ["ListedAt"] = T("timestamptz"),
                ["LastTickedDate"] = T("timestamptz")
            },
            ["Orders"] = new(StringComparer.Ordinal)
            {
                ["Id"] = T("int4"), ["UserId"] = T("int4"), ["StockId"] = T("int4"),
                ["Side"] = T("int4"), ["Type"] = T("int4"), ["Status"] = T("int4"),
                ["Quantity"] = T("int8"), ["LimitPrice"] = T("numeric"), ["FilledQuantity"] = T("int8"),
                ["FilledAmount"] = T("numeric"), ["ReservedCash"] = T("numeric"),
                ["CreatedAt"] = T("timestamptz"), ["ClosedAt"] = T("timestamptz")
            },
            ["Trades"] = new(StringComparer.Ordinal)
            {
                ["Id"] = T("int4"), ["StockId"] = T("int4"), ["BuyOrderId"] = T("int4"),
                ["SellOrderId"] = T("int4"), ["BuyerId"] = T("int4"), ["SellerId"] = T("int4"),
                ["Quantity"] = T("int8"), ["Price"] = T("numeric"), ["TotalValue"] = T("numeric"),
                ["TradedAt"] = T("timestamptz")
            },
            ["Holdings"] = new(StringComparer.Ordinal)
            {
                ["Id"] = T("int4"), ["UserId"] = T("int4"), ["StockId"] = T("int4"),
                ["Quantity"] = T("int8"), ["AverageBuyPrice"] = T("numeric")
            },
            ["Ipos"] = new(StringComparer.Ordinal)
            {
                ["Id"] = T("int4"), ["CompanyUserId"] = T("int4"), ["CompanyName"] = T("text"),
                ["Symbol"] = T("text"), ["Sector"] = T("text"), ["Description"] = T("text"),
                ["ContactEmail"] = T("text"), ["ContactPhone"] = T("text"), ["TotalShares"] = T("int8"),
                ["SharesApplied"] = T("int8"), ["PricePerShare"] = T("numeric"), ["Status"] = T("int4"),
                ["ProposedOpenDate"] = T("timestamptz"), ["OpenDate"] = T("timestamptz"),
                ["RejectionReason"] = T("text"), ["SubmittedAt"] = T("timestamptz"),
                ["ReviewedAt"] = T("timestamptz"), ["OpenedAt"] = T("timestamptz"),
                ["AllottedAt"] = T("timestamptz")
            },
            ["IpoApplications"] = new(StringComparer.Ordinal)
            {
                ["Id"] = T("int4"), ["IpoId"] = T("int4"), ["UserId"] = T("int4"),
                ["SharesRequested"] = T("int8"), ["SharesAllotted"] = T("int8"),
                ["AmountPaid"] = T("numeric"), ["Status"] = T("int4"), ["AppliedAt"] = T("timestamptz")
            },
            ["LedgerEntries"] = new(StringComparer.Ordinal)
            {
                ["Id"] = T("int4"), ["UserId"] = T("int4"), ["Type"] = T("text"),
                ["Description"] = T("text"), ["Amount"] = T("numeric"), ["BalanceAfter"] = T("numeric"),
                ["ReferenceId"] = T("text"), ["HappenedAt"] = T("timestamptz")
            },
            ["Deposits"] = new(StringComparer.Ordinal)
            {
                ["Id"] = T("int4"), ["UserId"] = T("int4"), ["Amount"] = T("numeric"),
                ["Method"] = T("int4"), ["Status"] = T("int4"), ["ReferenceId"] = T("text"),
                ["MadeAt"] = T("timestamptz")
            },
            ["WatchlistItems"] = new(StringComparer.Ordinal)
            {
                ["Id"] = T("int4"), ["UserId"] = T("int4"), ["StockId"] = T("int4"),
                ["AddedAt"] = T("timestamptz")
            },
            ["PricePoints"] = new(StringComparer.Ordinal)
            {
                ["Id"] = T("int4"), ["StockId"] = T("int4"), ["Price"] = T("numeric"),
                ["RecordedAt"] = T("timestamptz")
            },
            ["NewsItems"] = new(StringComparer.Ordinal)
            {
                ["Id"] = T("int4"), ["Headline"] = T("text"), ["CreatedAt"] = T("timestamptz")
            },
            ["hgen_lifecycle_checkpoint"] = new(StringComparer.Ordinal)
            {
                ["name"] = T("text"), ["plan_version"] = T("text"), ["plan_hash"] = T("text"),
                ["stage"] = T("text"), ["position"] = T("int8"), ["business_time_utc"] = T("timestamptz"),
                ["committed_batches"] = T("int8"), ["state"] = T("jsonb"), ["updated_at_utc"] = T("timestamptz")
            },
            ["hgen_lifecycle_actions"] = new(StringComparer.Ordinal)
            {
                ["id"] = T("int8"), ["action_key"] = T("text"), ["stage"] = T("text"),
                ["business_time_utc"] = T("timestamptz"), ["kind"] = T("text"), ["details"] = T("jsonb"),
                ["recorded_at_utc"] = T("timestamptz")
            }
        };
    }

    public static async Task<string> ValidateAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction,
        string label, bool includeLifecycle, CancellationToken token)
    {
        var tables = includeLifecycle
            ? PromotionConstants.AppTableNames.Concat(new[] { "hgen_lifecycle_checkpoint", "hgen_lifecycle_actions" }).OrderBy(t => t, StringComparer.Ordinal).ToList()
            : PromotionConstants.AppTableNames.OrderBy(t => t, StringComparer.Ordinal).ToList();

        var actual = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        await using (var cmd = new NpgsqlCommand("""
            SELECT table_name, column_name, udt_name
            FROM information_schema.columns
            WHERE table_schema = 'public'
              AND table_name = ANY(string_to_array(@names, ','))
            ORDER BY table_name, ordinal_position
            """, connection, transaction))
        {
            cmd.Parameters.Add(new NpgsqlParameter("names", NpgsqlDbType.Text) { Value = string.Join(",", tables) });
            await using var reader = await cmd.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
            {
                var table = reader.GetString(0);
                var column = reader.GetString(1);
                var udt = reader.GetString(2);
                if (!actual.TryGetValue(table, out var columns))
                {
                    columns = new Dictionary<string, string>(StringComparer.Ordinal);
                    actual[table] = columns;
                }
                columns[column] = udt;
            }
        }

        foreach (var table in tables)
        {
            var expectedColumns = Expected[table];
            if (!actual.TryGetValue(table, out var actualColumns))
                throw new PromotionGateException("schema", $"{label} schema mismatch: missing table \"{table}\".");

            var missing = expectedColumns.Keys.Where(c => !actualColumns.ContainsKey(c)).OrderBy(c => c, StringComparer.Ordinal).ToList();
            var extra = actualColumns.Keys.Where(c => !expectedColumns.ContainsKey(c)).OrderBy(c => c, StringComparer.Ordinal).ToList();
            if (missing.Count > 0 || extra.Count > 0)
                throw new PromotionGateException("schema",
                    $"{label} schema mismatch on \"{table}\": missing=[{string.Join(",", missing)}] extra=[{string.Join(",", extra)}].");

            foreach (var (column, allowed) in expectedColumns)
            {
                var udt = actualColumns[column];
                if (!allowed.Contains(udt, StringComparer.Ordinal))
                    throw new PromotionGateException("schema",
                        $"{label} schema mismatch on \"{table}\".\"{column}\": expected {string.Join("/", allowed)}, got {udt}.");
            }
        }

        var digestLines = new List<string>();
        foreach (var table in tables.OrderBy(t => t, StringComparer.Ordinal))
        {
            foreach (var (column, udt) in actual[table].OrderBy(k => k.Key, StringComparer.Ordinal))
                digestLines.Add($"{table}.{column}:{udt}");
        }
        return RowHashing.Sha256Hex(System.Text.Encoding.UTF8.GetBytes(string.Join("\n", digestLines)));
    }
}
