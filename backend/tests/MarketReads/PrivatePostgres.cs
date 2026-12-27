using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using StockExchange.Infrastructure;
using Xunit;

// Each test run owns a cluster on a private Unix socket; each case gets a separate database.
public sealed class PrivatePostgres : IAsyncLifetime
{
    private string root = "";
    private string pgCtl = "";
    private string Data => Path.Combine(root, "data");

    public async Task InitializeAsync()
    {
        var bin = (await RunAsync("pg_config", "--bindir")).Trim();
        pgCtl = Path.Combine(bin, "pg_ctl");
        root = Directory.CreateTempSubdirectory("exchange-").FullName;
        try
        {
            await RunAsync(Path.Combine(bin, "initdb"), "-D", Data, "-U", "market_test", "-A", "trust", "--no-locale", "--no-sync");
            // Write the socket path as a PostgreSQL setting, not a shell command.
            var socket = root.Replace("\\", "\\\\").Replace("'", "''");
            await File.AppendAllTextAsync(Path.Combine(Data, "postgresql.conf"),
                $"\nlisten_addresses = ''\nunix_socket_directories = '{socket}'\nshared_buffers = '8MB'\nmax_connections = 12\n");
            await RunAsync(pgCtl, "-D", Data, "-l", Path.Combine(root, "postgres.log"), "-w", "start");
        }
        catch
        {
            await DisposeAsync();
            throw;
        }
    }

    public DbContextOptions<AppDbContext> Options(string database)
    {
        var connection = new NpgsqlConnectionStringBuilder
        {
            Host = root, Database = database, Username = "market_test", Pooling = false
        };
        return new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connection.ConnectionString).Options;
    }

    public async Task DisposeAsync()
    {
        if (!Directory.Exists(root)) return;
        if (File.Exists(Path.Combine(Data, "postmaster.pid")))
            await RunAsync(pgCtl, "-D", Data, "-m", "immediate", "-w", "stop");
        Directory.Delete(root, recursive: true);
    }

    private static async Task<string> RunAsync(string executable, params string[] arguments)
    {
        var start = new ProcessStartInfo(executable) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException($"Could not start {executable}.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await Task.WhenAll(output, error, process.WaitForExitAsync());
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"{executable} exited with {process.ExitCode}: {await error}");
        return await output;
    }
}
