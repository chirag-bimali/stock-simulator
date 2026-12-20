using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StockExchange.Infrastructure;

namespace StockExchange.HgenPilot;

internal sealed class PilotStore
{
    public const string CheckpointName = "hgen-pilot";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly AppDbContext _db;

    public PilotStore(AppDbContext db) => _db = db;

    private sealed class CheckpointRow
    {
        public string PlanVersion { get; set; } = "";
        public string PlanHash { get; set; } = "";
        public string Stage { get; set; } = "";
        public long Position { get; set; }
        public DateTime BusinessTimeUtc { get; set; }
        public string StateJson { get; set; } = "";
    }

    private sealed class CheckpointState
    {
        public int? CompanyUserId { get; set; }
        public int? OfficerUserId { get; set; }
        public int? IpoId { get; set; }
        public int? StockId { get; set; }
    }

    public async Task EnsureSchemaAsync(CancellationToken token = default)
    {
        await _db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS hgen_pilot_checkpoint (
                name text PRIMARY KEY,
                plan_version text NOT NULL,
                plan_hash text NOT NULL,
                stage text NOT NULL,
                position bigint NOT NULL,
                business_time_utc timestamptz NOT NULL,
                state jsonb NOT NULL,
                updated_at_utc timestamptz NOT NULL
            );
            CREATE TABLE IF NOT EXISTS hgen_pilot_actions (
                id bigserial PRIMARY KEY,
                action_key text NOT NULL UNIQUE,
                stage text NOT NULL,
                business_time_utc timestamptz NOT NULL,
                kind text NOT NULL,
                details jsonb NOT NULL,
                recorded_at_utc timestamptz NOT NULL
            );
            """, token);
    }

    public async Task<(PilotCheckpoint Checkpoint, bool Resumed)> LoadOrCreateAsync(PilotPlan plan, CancellationToken token = default)
    {
        await EnsureSchemaAsync(token);
        var loaded = await LoadAsync(token);
        if (loaded != null)
        {
            Validate(plan, loaded);
            return (loaded, loaded.Stage != "registration" || loaded.Position != 0);
        }

        var initial = new PilotCheckpoint
        {
            PlanVersion = plan.PlanVersionValue,
            PlanHash = plan.PlanHash,
            Stage = "registration",
            Position = 0,
            BusinessTimeUtc = plan.RegistrationStartUtc
        };

        await using var tx = await _db.Database.BeginTransactionAsync(token);
        try
        {
            await SaveCheckpointAsync(initial, token);
            await tx.CommitAsync(token);
        }
        catch
        {
            await tx.RollbackAsync(token);
            throw;
        }
        finally
        {
            _db.ChangeTracker.Clear();
        }
        return (initial, false);
    }

    public async Task<PilotCheckpoint?> LoadAsync(CancellationToken token = default)
    {
        var row = await _db.Database.SqlQuery<CheckpointRow>($"""
            SELECT plan_version AS "PlanVersion", plan_hash AS "PlanHash", stage AS "Stage",
                   position AS "Position", business_time_utc AS "BusinessTimeUtc",
                   state::text AS "StateJson"
            FROM hgen_pilot_checkpoint WHERE name = {CheckpointName}
            """).FirstOrDefaultAsync(token);
        if (row == null) return null;
        var state = string.IsNullOrWhiteSpace(row.StateJson)
            ? new CheckpointState()
            : JsonSerializer.Deserialize<CheckpointState>(row.StateJson, JsonOptions) ?? new CheckpointState();
        return new PilotCheckpoint
        {
            PlanVersion = row.PlanVersion,
            PlanHash = row.PlanHash,
            Stage = row.Stage,
            Position = row.Position,
            BusinessTimeUtc = DateTime.SpecifyKind(row.BusinessTimeUtc, DateTimeKind.Utc),
            CompanyUserId = state.CompanyUserId,
            OfficerUserId = state.OfficerUserId,
            IpoId = state.IpoId,
            StockId = state.StockId
        };
    }

    private static void Validate(PilotPlan plan, PilotCheckpoint checkpoint)
    {
        if (checkpoint.PlanVersion != plan.PlanVersionValue || checkpoint.PlanHash != plan.PlanHash)
            throw new InvalidOperationException(
                $"Checkpoint plan {checkpoint.PlanVersion}/{checkpoint.PlanHash} does not match current plan " +
                $"{plan.PlanVersionValue}/{plan.PlanHash}. Use a fresh HGEN_ROOT or the original plan options.");
    }

    public async Task SaveCheckpointAsync(PilotCheckpoint checkpoint, CancellationToken token = default)
    {
        var stateJson = JsonSerializer.Serialize(new CheckpointState
        {
            CompanyUserId = checkpoint.CompanyUserId,
            OfficerUserId = checkpoint.OfficerUserId,
            IpoId = checkpoint.IpoId,
            StockId = checkpoint.StockId
        }, JsonOptions);

        await _db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO hgen_pilot_checkpoint
                (name, plan_version, plan_hash, stage, position, business_time_utc, state, updated_at_utc)
            VALUES ({CheckpointName}, {checkpoint.PlanVersion}, {checkpoint.PlanHash}, {checkpoint.Stage},
                    {checkpoint.Position}, {checkpoint.BusinessTimeUtc}, CAST({stateJson} AS jsonb), {checkpoint.BusinessTimeUtc})
            ON CONFLICT (name) DO UPDATE SET
                plan_version = EXCLUDED.plan_version,
                plan_hash = EXCLUDED.plan_hash,
                stage = EXCLUDED.stage,
                position = EXCLUDED.position,
                business_time_utc = EXCLUDED.business_time_utc,
                state = EXCLUDED.state,
                updated_at_utc = EXCLUDED.updated_at_utc
            """, token);
    }

    public async Task AppendActionAsync(string key, string stage, DateTime businessTimeUtc, string kind,
        object details, CancellationToken token = default)
    {
        var json = JsonSerializer.Serialize(details, JsonOptions);
        await _db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO hgen_pilot_actions
                (action_key, stage, business_time_utc, kind, details, recorded_at_utc)
            VALUES ({key}, {stage}, {businessTimeUtc}, {kind}, CAST({json} AS jsonb), {businessTimeUtc})
            """, token);
    }
}
