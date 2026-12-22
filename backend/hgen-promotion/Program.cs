using System.Globalization;
using System.Text.Json;
using Npgsql;

namespace StockExchange.HgenPromotion;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        try
        {
            if (Environment.GetEnvironmentVariable("HGEN_PROMOTION_OPERATOR") != "1")
                throw new PromotionGateException("safety",
                    "Operator-only: set HGEN_PROMOTION_OPERATOR=1 to run the offline HGEN promotion importer.");

            var cli = Parse(args);
            var source = BuildConnectionString(cli.SourceSocket, cli.SourcePort, cli.SourceDatabase, cli.SourceUser);
            var target = BuildConnectionString(cli.TargetSocket, cli.TargetPort, cli.TargetDatabase, cli.TargetUser);
            var confirm = Environment.GetEnvironmentVariable("HGEN_PROMOTION_CONFIRM") == "1";
            var options = new PromotionOptions(
                source,
                target,
                cli.Exports,
                cli.ExpectedSummarySha256,
                cli.Profile,
                cli.Mode,
                confirm);
            var result = await new PromotionImporter().RunAsync(options);
            Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            return 0;
        }
        catch (PromotionGateException ex)
        {
            Console.Error.WriteLine($"HGEN promotion failed [{ex.Gate}]: {ex.Message}");
            return 2;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("HGEN promotion failed: " + ex.Message);
            return 1;
        }
    }

    private sealed record CliOptions(
        string SourceSocket, int SourcePort, string SourceDatabase, string SourceUser,
        string TargetSocket, int TargetPort, string TargetDatabase, string TargetUser,
        string Exports, PromotionMode Mode, PromotionProfile Profile, string ExpectedSummarySha256);

    private static CliOptions Parse(string[] args)
    {
        string? sourceSocket = null, targetSocket = null, sourceDb = null, targetDb = null, exports = null;
        var sourcePort = 5432;
        var targetPort = 5432;
        var sourceUser = "hgen";
        var targetUser = "stockapp";
        var mode = PromotionMode.DryRun;
        var profile = PromotionProfile.Production;
        var expectedSummary = PromotionConstants.ProductionSummarySha256;

        for (var i = 0; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new PromotionGateException("safety", "Missing value for " + args[i]);
            switch (args[i])
            {
                case "--source-socket": sourceSocket = Next(); break;
                case "--source-port": sourcePort = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--source-database": sourceDb = Next(); break;
                case "--source-user": sourceUser = Next(); break;
                case "--target-socket": targetSocket = Next(); break;
                case "--target-port": targetPort = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--target-database": targetDb = Next(); break;
                case "--target-user": targetUser = Next(); break;
                case "--exports": exports = Next(); break;
                case "--mode":
                    var modeText = Next();
                    mode = modeText switch
                    {
                        "dry-run" => PromotionMode.DryRun,
                        "apply" => PromotionMode.Apply,
                        _ => throw new PromotionGateException("safety", "Unknown --mode (use dry-run or apply): " + modeText)
                    };
                    break;
                case "--profile":
                    var profileText = Next();
                    profile = profileText switch
                    {
                        "production" => PromotionProfile.Production,
                        "fixture" => PromotionProfile.Fixture,
                        _ => throw new PromotionGateException("safety", "Unknown --profile (use production or fixture): " + profileText)
                    };
                    break;
                case "--expected-summary-sha256": expectedSummary = Next(); break;
                default: throw new PromotionGateException("safety", "Unknown argument: " + args[i]);
            }
        }

        RequireSocket(sourceSocket, "--source-socket");
        RequireSocket(targetSocket, "--target-socket");
        if (string.IsNullOrWhiteSpace(sourceDb) || string.IsNullOrWhiteSpace(targetDb))
            throw new PromotionGateException("safety", "--source-database and --target-database are required.");
        if (string.IsNullOrWhiteSpace(exports) || !Path.IsPathFullyQualified(exports))
            throw new PromotionGateException("safety", "--exports must be an absolute path.");
        if (sourcePort is <= 0 or > 65535 || targetPort is <= 0 or > 65535)
            throw new PromotionGateException("safety", "Ports must be between 1 and 65535.");
        if (expectedSummary.Trim().Length != 64 || !expectedSummary.Trim().All(Uri.IsHexDigit))
            throw new PromotionGateException("safety", "--expected-summary-sha256 must be 64 hex characters.");
        return new CliOptions(sourceSocket!, sourcePort, sourceDb, sourceUser,
            targetSocket!, targetPort, targetDb, targetUser, exports, mode, profile,
            expectedSummary.Trim().ToLowerInvariant());
    }

    private static void RequireSocket(string? socket, string name)
    {
        if (string.IsNullOrWhiteSpace(socket) || !Path.IsPathFullyQualified(socket) || !socket.StartsWith('/'))
            throw new PromotionGateException("safety", $"{name} must be an absolute private Unix socket directory; TCP/live hosts are refused.");
    }

    private static string BuildConnectionString(string socket, int port, string database, string user) =>
        new NpgsqlConnectionStringBuilder
        {
            Host = socket,
            Port = port,
            Database = database,
            Username = user,
            Pooling = false,
            Timeout = 30
        }.ConnectionString;
}
