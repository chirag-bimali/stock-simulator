using System.Data;
using Npgsql;
using NpgsqlTypes;

namespace StockExchange.HgenPromotion;

public sealed class PromotionImporter
{
    private const long AdvisoryLockKey = 1212630350L;

    public async Task<ImportResult> RunAsync(PromotionOptions options, CancellationToken token = default)
    {
        ValidateOptions(options);

        var manifest = await ExportEvidence.LoadAndValidateAsync(options, token);

        await using var source = new NpgsqlConnection(options.SourceConnectionString);
        await source.OpenAsync(token);
        await using var sourceTx = (NpgsqlTransaction)await source.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        await Db.ExecuteAsync(source, sourceTx, "SET TRANSACTION READ ONLY", token);

        var snapshot = await SourceValidator.ValidateAsync(source, sourceTx, manifest, options, token);

        await using var target = new NpgsqlConnection(options.TargetConnectionString);
        await target.OpenAsync(token);

        if (options.Mode == PromotionMode.DryRun)
        {
            await using var readTx = (NpgsqlTransaction)await target.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
            await Db.ExecuteAsync(target, readTx, "SET TRANSACTION READ ONLY", token);
            await SchemaValidator.ValidateAsync(target, readTx, "target", includeLifecycle: false, token);
            var state = await ProvenanceStore.InspectAsync(target, readTx, snapshot, manifest, token);
            var checks = new List<string> { "source-exports-checksum-schema-and-ohlcv-verified" };
            if (state.IsRerun)
            {
                checks.AddRange(await Verification.VerifyRerunAsync(source, sourceTx, target, readTx, snapshot, manifest,
                    state.RunId!.Value, token));
            }
            else
            {
                await CollisionChecker.CheckAsync(source, sourceTx, target, readTx, token);
                checks.Add("collision-gate-clear");
            }
            var before = await CaptureTargetStateAsync(target, readTx, token);
            await readTx.RollbackAsync(token);
            return BuildResult(options, manifest, snapshot, dryRun: true, applied: false, noop: state.IsRerun,
                runId: state.RunId, before.Counts, before.Counts, new Dictionary<string, long>(), checks);
        }

        if (!options.ConfirmApply)
            throw new PromotionGateException("safety",
                "Apply mode requires HGEN_PROMOTION_CONFIRM=1 (or ConfirmApply=true in the operator API).");

        await using var tx = (NpgsqlTransaction)await target.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
        try
        {
            await Db.ExecuteAsync(target, tx, "SET LOCAL lock_timeout = '10s'", token);
            await using (var lockCmd = new NpgsqlCommand("SELECT pg_advisory_xact_lock(@key, 1)", target, tx))
            {
                Db.Add(lockCmd, "key", NpgsqlDbType.Integer).Value = checked((int)AdvisoryLockKey);
                await lockCmd.ExecuteNonQueryAsync(token);
            }

            await SchemaValidator.ValidateAsync(target, tx, "target", includeLifecycle: false, token);
            await Db.ExecuteAsync(target, tx, """
                LOCK TABLE "Users", "Stocks", "Ipos", "IpoApplications", "Deposits", "Orders",
                           "Trades", "Holdings", "LedgerEntries", "PricePoints", "WatchlistItems",
                           "NewsItems"
                IN EXCLUSIVE MODE
                """, token);

            var state = await ProvenanceStore.InspectAsync(target, tx, snapshot, manifest, token);
            if (state.IsRerun)
            {
                var rerunChecks = await Verification.VerifyRerunAsync(source, sourceTx, target, tx, snapshot, manifest,
                    state.RunId!.Value, token);
                var counts = await CaptureTargetStateAsync(target, tx, token);
                await tx.RollbackAsync(token);
                return BuildResult(options, manifest, snapshot, dryRun: false, applied: false, noop: true,
                    runId: state.RunId, counts.Counts, counts.Counts, new Dictionary<string, long>(), rerunChecks);
            }

            await ProvenanceStore.CreateSchemaAsync(target, tx, token);
            await CollisionChecker.CheckAsync(source, sourceTx, target, tx, token);
            var before = await CaptureTargetStateAsync(target, tx, token);
            var runId = await ProvenanceStore.InsertRunPendingAsync(target, tx, snapshot, manifest, before.Counts, token);
            var offsets = await PromotionInserter.InsertAllAsync(source, sourceTx, target, tx, snapshot, runId,
                before.MaxIds, token);
            await PromotionInserter.AdvanceSequencesAsync(target, tx, token);
            await ProvenanceStore.InsertEvidenceAsync(target, tx, runId, manifest, token);
            var checks = await Verification.VerifyFreshAsync(source, sourceTx, target, tx, manifest, snapshot, runId,
                before.Counts, offsets, token);
            var afterCounts = (await CaptureTargetStateAsync(target, tx, token)).Counts;
            await ProvenanceStore.MarkRunCompletedAsync(target, tx, runId, token);
            await tx.CommitAsync(token);

            return BuildResult(options, manifest, snapshot, dryRun: false, applied: true, noop: false, runId: runId,
                before.Counts, afterCounts, offsets, checks);
        }
        catch
        {
            try { await tx.RollbackAsync(CancellationToken.None); } catch { /* transaction already ended */ }
            throw;
        }
    }

    private static void ValidateOptions(PromotionOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.SourceConnectionString) ||
            string.IsNullOrWhiteSpace(options.TargetConnectionString))
            throw new PromotionGateException("safety", "Source and target connection strings are required.");
        if (string.Equals(options.SourceConnectionString, options.TargetConnectionString, StringComparison.Ordinal))
            throw new PromotionGateException("safety", "Source and target connections must be distinct.");
        EndpointSafety.Validate(options.SourceConnectionString, options.TargetConnectionString);
        if (string.IsNullOrWhiteSpace(options.ExportDirectory))
            throw new PromotionGateException("safety", "Export directory is required.");
        if (options.Profile is not (PromotionProfile.Production or PromotionProfile.Fixture))
            throw new PromotionGateException("safety", "Unknown promotion profile.");
        if (options.Mode is not (PromotionMode.DryRun or PromotionMode.Apply))
            throw new PromotionGateException("safety", "Unknown promotion mode.");
        if (options.Mode == PromotionMode.Apply && !options.ConfirmApply)
            throw new PromotionGateException("safety", "Apply mode requires explicit confirmation.");
    }

    private static ImportResult BuildResult(PromotionOptions options, ExportManifest manifest, SourceSnapshot snapshot,
        bool dryRun, bool applied, bool noop, long? runId, Dictionary<string, long> before,
        Dictionary<string, long> after, Dictionary<string, long> offsets, List<string> checks) =>
        new()
        {
            ImporterVersion = PromotionConstants.ImporterVersion,
            Mode = dryRun ? "dry-run" : "apply",
            Profile = options.Profile == PromotionProfile.Production ? "production" : "fixture",
            DryRun = dryRun,
            Applied = applied,
            Noop = noop,
            VerificationPassed = true,
            SummarySha256 = manifest.SummarySha256,
            PlanVersion = manifest.PlanVersion,
            PlanHash = manifest.PlanHash,
            SourceFingerprint = snapshot.SourceFingerprint,
            SchemaDigest = snapshot.SchemaDigest,
            RunId = runId,
            Counts = new Dictionary<string, long>(snapshot.Counts, StringComparer.Ordinal),
            Totals = new Dictionary<string, decimal>(manifest.Totals, StringComparer.Ordinal),
            TargetBeforeCounts = new Dictionary<string, long>(before, StringComparer.Ordinal),
            TargetAfterCounts = new Dictionary<string, long>(after, StringComparer.Ordinal),
            TargetOffsets = new Dictionary<string, long>(offsets, StringComparer.Ordinal),
            Checks = checks
        };

    private static async Task<(Dictionary<string, long> Counts, Dictionary<string, long> MaxIds)> CaptureTargetStateAsync(
        NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken token)
    {
        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var table in PromotionConstants.AppTableNames.Append("Settings"))
            counts[table] = await Db.LongAsync(connection, transaction, $"SELECT COUNT(*)::bigint FROM \"{table}\"", token);
        var maxIds = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var table in PromotionConstants.IdTableNames)
            maxIds[table] = await Db.LongAsync(connection, transaction,
                $"SELECT COALESCE(MAX(\"Id\"),0)::bigint FROM \"{table}\"", token);
        return (counts, maxIds);
    }
}

internal static class CollisionChecker
{
    public static async Task CheckAsync(NpgsqlConnection source, NpgsqlTransaction sourceTx,
        NpgsqlConnection target, NpgsqlTransaction targetTx, CancellationToken token)
    {
        var sourceEmails = await ReadStringsAsync(source, sourceTx, "SELECT \"Email\" FROM \"Users\"", token);
        var targetEmails = new HashSet<string>(
            (await ReadStringsAsync(target, targetTx, "SELECT \"Email\" FROM \"Users\"", token)).Select(Normalization.Identity),
            StringComparer.Ordinal);
        foreach (var email in sourceEmails)
        {
            if (targetEmails.Contains(Normalization.Identity(email)))
                throw new PromotionGateException("collision",
                    $"Target already has a user matching imported email (trimmed, case-insensitive) {email}; refusing to merge or overwrite.");
        }

        var sourceSymbols = await ReadStringsAsync(source, sourceTx, "SELECT \"Symbol\" FROM \"Stocks\"", token);
        var targetSymbols = new HashSet<string>(
            (await ReadStringsAsync(target, targetTx, "SELECT \"Symbol\" FROM \"Stocks\"", token)).Select(Normalization.Symbol),
            StringComparer.Ordinal);
        foreach (var symbol in sourceSymbols)
        {
            if (targetSymbols.Contains(Normalization.Symbol(symbol)))
                throw new PromotionGateException("collision",
                    $"Target already has a stock matching imported symbol (trimmed, case-insensitive) {symbol}; refusing to overwrite.");
        }

        var sourceIpoSymbols = await ReadStringsAsync(source, sourceTx, "SELECT \"Symbol\" FROM \"Ipos\"", token);
        var targetIpoSymbols = new HashSet<string>(
            (await ReadStringsAsync(target, targetTx, "SELECT \"Symbol\" FROM \"Ipos\"", token)).Select(Normalization.Symbol),
            StringComparer.Ordinal);
        foreach (var symbol in sourceIpoSymbols)
        {
            if (targetIpoSymbols.Contains(Normalization.Symbol(symbol)))
                throw new PromotionGateException("collision",
                    $"Target already has an IPO matching imported symbol (trimmed, case-insensitive) {symbol}; refusing to overwrite.");
        }
    }

    private static async Task<List<string>> ReadStringsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        string sql, CancellationToken token)
    {
        var result = new List<string>();
        await using var cmd = new NpgsqlCommand(sql, connection, transaction);
        await using var reader = await cmd.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
            result.Add(reader.GetString(0));
        return result;
    }
}
