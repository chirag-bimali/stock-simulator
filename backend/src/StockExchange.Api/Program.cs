using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using StockExchange.Application.Services;
using StockExchange.Api.ManagedCompose;
using StockExchange.Infrastructure;

var managedSettings = ManagedDatabaseSettings.LoadFromEnvironment();
var builder = WebApplication.CreateBuilder(args);

// Keep the normal default while honoring standard --urls / ASPNETCORE_URLS configuration.
builder.WebHost.UseUrls(builder.Configuration["urls"] ?? "http://0.0.0.0:5080");

// ---------- Database: PostgreSQL ----------
var connectionString = managedSettings?.ConnectionString ?? builder.Configuration.GetConnectionString("Default")
    ?? "Host=127.0.0.1;Port=5432;Database=stock_exchange;Username=stockapp;Password=stockapp";
builder.Services.AddDbContext<AppDbContext>(options => options.UseNpgsql(connectionString));
builder.Services.AddScoped<StockExchange.Application.IAppDatabase>(sp => sp.GetRequiredService<AppDbContext>());

// ---------- Login tokens ----------
var jwtSecret = builder.Configuration["Jwt:Secret"];
if (string.IsNullOrWhiteSpace(jwtSecret) || Encoding.UTF8.GetByteCount(jwtSecret) < 32)
    throw new InvalidOperationException("Set Jwt__Secret to a private signing key of at least 32 bytes.");
var jwtIssuer = builder.Configuration["Jwt:Issuer"] ?? "stock-exchange";
builder.Services.AddSingleton<StockExchange.Application.ITokenService>(new TokenService(jwtSecret, jwtIssuer));

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwtIssuer,
            ValidateAudience = true,
            ValidAudience = jwtIssuer,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSecret)),
            ValidateLifetime = true
        };
    });
builder.Services.AddAuthorization();

// ---------- The services that do the actual work ----------
builder.Services.AddScoped<AccountService>();
builder.Services.AddScoped<MarketService>();
builder.Services.AddScoped<TradingService>();
builder.Services.AddScoped<WalletService>();
builder.Services.AddScoped<IpoService>();
builder.Services.AddScoped<PortfolioService>();
builder.Services.AddScoped<AdminService>();
builder.Services.AddScoped<BotTrader>();
builder.Services.AddScoped<ExpansionStrategyTrader>();
builder.Services.AddScoped<FictionalExpansionService>();

// The legacy simulation keeps its normal behavior unless explicitly turned off.
var legacyBotsEnabled = builder.Configuration.GetValue("SimulatedMarket:LegacyBotsEnabled", true);
var expansionOptions = new FictionalExpansionOptions();
builder.Configuration.GetSection("FictionalExpansion").Bind(expansionOptions);
expansionOptions.Validate();
if (managedSettings is not null && expansionOptions.Enabled)
    throw new InvalidOperationException("FictionalExpansion:Enabled must be false in managed database mode.");
builder.Services.AddSingleton(expansionOptions);

// ---------- Official sandbox-only payment providers ----------
var paymentSettings = builder.Configuration.GetSection("Payments").Get<SandboxPaymentSettings>() ?? new SandboxPaymentSettings();
builder.Services.AddSingleton(paymentSettings);
builder.Services.AddHttpClient<SandboxPaymentService>(client => client.Timeout = TimeSpan.FromSeconds(8))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });

// Managed serving only opts into the legacy bot/IPO workers through the managed environment flags.
// The fictional expansion remains a legacy-only rehearsal feature.
if (managedSettings is null)
{
    // Background services can be disabled for private rehearsal hosts; production defaults remain unchanged.
    if (legacyBotsEnabled)
        builder.Services.AddHostedService<BotTraderHostedService>();
    if (builder.Configuration.GetValue("BackgroundWorkers:IpoOpeningEnabled", true))
        builder.Services.AddHostedService<IpoOpeningHostedService>();
    if (expansionOptions.Enabled)
        builder.Services.AddHostedService<FictionalExpansionHostedService>();
}
else
{
    if (managedSettings.EnableBotTrader)
        builder.Services.AddHostedService<BotTraderHostedService>();
    if (managedSettings.EnableIpoOpening)
        builder.Services.AddHostedService<IpoOpeningHostedService>();
}

// ---------- Web API ----------
builder.Services.AddControllers();
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod()));
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

var app = builder.Build();
var developmentAccounts = managedSettings is null && app.Environment.IsDevelopment();
var adminPassword = builder.Configuration["Bootstrap:AdminPassword"];
var secureDemoAccounts = args.Contains("--secure-demo-accounts");
if (secureDemoAccounts && (developmentAccounts || managedSettings is { Mode: not ManagedDatabaseMode.Serve }))
    throw new InvalidOperationException("Run --secure-demo-accounts against the configured production serving database.");

// Legacy mode keeps its original EnsureCreated/payment-upgrade/seed startup behavior.
// Managed init and import modes are one-shot processes; only serve continues to host HTTP.
if (managedSettings is null)
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await db.Database.EnsureCreatedAsync();
    await PaymentSchemaUpgrade.EnsureCreatedAsync(db);
    await BotExpansionSchemaUpgrade.EnsureCreatedAsync(db);
    await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Trades" ADD COLUMN IF NOT EXISTS "SellerAverageBuyPrice" numeric(18,4)""");
    await db.Database.ExecuteSqlRawAsync("""ALTER TABLE "Users" ADD COLUMN IF NOT EXISTS "IsAutomated" boolean NOT NULL DEFAULT false""");
    await DatabaseSeeder.SeedAsync(db, developmentAccounts, adminPassword);
}
else
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await ManagedDatabaseLifecycle.WaitForDatabaseAsync(db, TimeSpan.FromSeconds(60));
    var lifecycle = new ManagedDatabaseLifecycle(db, managedSettings);
    switch (managedSettings.Mode)
    {
        case ManagedDatabaseMode.InitializeFresh:
            await lifecycle.InitializeFreshAsync(adminPassword);
            return;
        case ManagedDatabaseMode.VerifyImport:
            await lifecycle.VerifyImportAsync();
            return;
        case ManagedDatabaseMode.Serve:
            await lifecycle.ValidateReadyAsync();
            break;
        default:
            throw new InvalidOperationException("Unsupported managed database mode.");
    }
}

if (!developmentAccounts)
{
    using var scope = app.Services.CreateScope();
    await DatabaseSeeder.CheckDemoPasswordsAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>(), secureDemoAccounts, adminPassword);
    if (secureDemoAccounts) return;
}

app.UseSwagger();
app.UseSwaggerUI();
app.UseCors();
app.UseAuthentication();
app.UseAuthorization();

// Turn AppProblem errors into clean JSON messages the frontend can show.
app.Use(async (context, next) =>
{
    try
    {
        await next();
    }
    catch (StockExchange.Application.AppProblem problem)
    {
        context.Response.StatusCode = problem.StatusCode;
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsJsonAsync(new { message = problem.Message });
    }
});

app.MapControllers();
app.MapGet("/api/health", () => Results.Ok(new { status = "ok", time = DateTime.UtcNow }));
if (managedSettings is not null)
{
    app.MapGet("/api/ready", async (AppDbContext db, CancellationToken requestAborted) =>
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(requestAborted);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            await new ManagedDatabaseLifecycle(db, managedSettings).ValidateReadyAsync(timeout.Token);
            return Results.Ok(new { status = "ready" });
        }
        catch (OperationCanceledException) when (requestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Database not ready");
        }
    });
}

app.Run();

/// <summary>A background worker that runs one short job every few seconds, each time with a fresh service scope.</summary>
public abstract class RepeatingHostedService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TimeSpan _every;

    protected RepeatingHostedService(IServiceScopeFactory scopeFactory, int everySeconds)
    {
        _scopeFactory = scopeFactory;
        _every = TimeSpan.FromSeconds(everySeconds);
    }

    /// <summary>The job to run each time.</summary>
    protected abstract Task RunOnceAsync(IServiceProvider services);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(_every, stoppingToken);
                using var scope = _scopeFactory.CreateScope();
                await RunOnceAsync(scope.ServiceProvider);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception)
            {
                // Keep the server alive even if one run fails.
            }
        }
    }
}

/// <summary>Lets the bots trade every 4 seconds while the API is running.</summary>
public class BotTraderHostedService : RepeatingHostedService
{
    public BotTraderHostedService(IServiceScopeFactory scopeFactory) : base(scopeFactory, 4) { }

    protected override Task RunOnceAsync(IServiceProvider services) =>
        services.GetRequiredService<BotTrader>().RunRoundAsync();
}

/// <summary>Opens verified IPOs automatically when their opening date arrives (checked every 5 seconds).</summary>
public class IpoOpeningHostedService : RepeatingHostedService
{
    public IpoOpeningHostedService(IServiceScopeFactory scopeFactory) : base(scopeFactory, 5) { }

    protected override Task RunOnceAsync(IServiceProvider services) =>
        services.GetRequiredService<IpoService>().OpenDueIposAsync();
}

/// <summary>Runs the explicitly enabled fictional pilot in one bounded serial worker.</summary>
public sealed class FictionalExpansionHostedService : RepeatingHostedService
{
    private readonly ILogger<FictionalExpansionHostedService> _logger;
    private string _lastMessage = "";

    public FictionalExpansionHostedService(IServiceScopeFactory scopeFactory,
        ILogger<FictionalExpansionHostedService> logger) : base(scopeFactory, 4) => _logger = logger;

    protected override async Task RunOnceAsync(IServiceProvider services)
    {
        try
        {
            var status = await services.GetRequiredService<FictionalExpansionService>().EnsureTestPilotAsync();
            if (status.Detail != _lastMessage && status.Detail.StartsWith("Deferred", StringComparison.Ordinal))
                _logger.LogWarning("Fictional expansion deferred: {Detail}", status.Detail);
            _lastMessage = status.Detail;
            if (status.Enabled && !status.Stopped)
            {
                var round = await services.GetRequiredService<ExpansionStrategyTrader>().RunRoundAsync();
                if (!round.Ran && round.Detail.StartsWith("Deferred", StringComparison.Ordinal))
                    _logger.LogWarning("Fictional expansion scheduler deferred: {Detail}", round.Detail);
            }
        }
        catch (Exception exception)
        {
            var message = exception.GetType().Name + ": " + exception.Message;
            if (message != _lastMessage)
                _logger.LogError(exception, "Fictional expansion round failed; no legacy orders were drained or changed.");
            _lastMessage = message;
            throw;
        }
    }
}
