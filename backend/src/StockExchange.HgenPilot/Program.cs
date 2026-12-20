using System.Globalization;
using System.Text.Json;
using Npgsql;
using StockExchange.HgenPilot;

namespace StockExchange.HgenPilot;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        try
        {
            if (Environment.GetEnvironmentVariable("HGEN_GUARDED") != "1")
                throw new InvalidOperationException("Run through backend/hgen-pilot/run.sh inside the guarded systemd unit.");
            var cli = Parse(args);
            var baseDate = cli.BaseDate ?? PilotPlan.DefaultBaseDate;
            var plan = new PilotPlan(new PilotPlanOptions(
                baseDate,
                Seed: cli.Seed,
                InitialInvestors: 600,
                TargetInvestors: 1000,
                IpoTotalShares: 20000,
                IpoPrice: 100m,
                MinApplicationShares: 10));
            var connection = new NpgsqlConnectionStringBuilder
            {
                Host = cli.Socket,
                Port = cli.Port,
                Database = cli.Database,
                Username = cli.User,
                Pooling = false,
                Timeout = 30
            }.ConnectionString;
            var runner = new PilotRunner(new PilotRunOptions(plan, connection, cli.Root, cli.StopAfterBatches));
            var result = await runner.RunAsync();
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                completed = result.Completed,
                stoppedEarly = result.StoppedEarly,
                resumed = result.ResumedFromCheckpoint,
                committedBatches = result.CommittedBatches,
                stage = result.Checkpoint.Stage,
                exportDirectory = result.ExportDirectory,
                verificationPassed = result.Report?.Passed,
                checks = result.Report?.Checks.Count
            }, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("HGEN pilot failed: " + ex.Message);
            return 1;
        }
    }

    private sealed record CliOptions(string Root, string Socket, int Port, string Database, string User,
        DateOnly? BaseDate, int Seed, int? StopAfterBatches);

    private static CliOptions Parse(string[] args)
    {
        string? root = null, socket = null, database = "hgen_pilot", user = "hgen";
        var port = 5432;
        DateOnly? baseDate = null;
        var seed = 20240101;
        int? stopAfter = null;
        for (var i = 0; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException("Missing value for " + args[i]);
            switch (args[i])
            {
                case "--root": root = Next(); break;
                case "--socket": socket = Next(); break;
                case "--port": port = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--database": database = Next(); break;
                case "--user": user = Next(); break;
                case "--base-date":
                    baseDate = DateOnly.ParseExact(Next(), "yyyy-MM-dd", CultureInfo.InvariantCulture);
                    break;
                case "--seed": seed = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--stop-after-batches": stopAfter = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                default: throw new ArgumentException("Unknown argument: " + args[i]);
            }
        }
        if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root))
            throw new ArgumentException("--root must be an absolute HGEN_ROOT path.");
        if (string.IsNullOrWhiteSpace(socket) || !Path.IsPathFullyQualified(socket))
            throw new ArgumentException("--socket must be an absolute private PostgreSQL socket directory.");
        if (port is <= 0 or > 65535 || string.IsNullOrWhiteSpace(database) || string.IsNullOrWhiteSpace(user))
            throw new ArgumentException("Invalid private database arguments.");
        return new CliOptions(root, socket, port, database, user, baseDate, seed, stopAfter);
    }
}
