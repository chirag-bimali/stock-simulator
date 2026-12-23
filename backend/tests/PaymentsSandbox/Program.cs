using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StockExchange.Application;
using StockExchange.Application.Contracts;
using StockExchange.Application.Services;
using StockExchange.Domain.Entities;
using StockExchange.Domain.Enums;
using StockExchange.Infrastructure;

if (args.Length != 1 || !Path.IsPathFullyQualified(args[0]) || !Directory.Exists(Path.Combine(args[0], "data/base")))
    throw new ArgumentException("Use run.sh to create a disposable PostgreSQL cluster.");
var cs = new Npgsql.NpgsqlConnectionStringBuilder { Host = args[0], Database = "postgres", Username = "payments_test" }.ConnectionString;
var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(cs).Options;
await using var db = new AppDbContext(options);
await db.Database.EnsureCreatedAsync();
var user = new User { FullName = "Payment fixture", Email = "payment-fixture@example.invalid", WalletBalance = 100m };
db.Users.Add(user);
await db.SaveChangesAsync();
var wallet = new WalletService(db);

try
{
    await wallet.DepositAsync(user.Id, new DepositRequest(12.34m, "ESewa", null));
    throw new Exception("FAIL: generic deposit credited eSewa without provider verification");
}
catch (AppProblem problem) when (problem.StatusCode == 400)
{
    Console.WriteLine("PASS: generic deposit rejects provider settlement");
}
db.ChangeTracker.Clear();
Check(await db.Users.Where(u => u.Id == user.Id).Select(u => u.WalletBalance).SingleAsync() == 100m,
    "provider request does not change virtual wallet balance");
Check(!await db.Deposits.AnyAsync(), "provider request does not create a completed deposit");
var bank = await wallet.DepositAsync(user.Id, new DepositRequest(12.34m, "BankTransfer", null));
db.ChangeTracker.Clear();
Check(bank.Status == "Completed" && bank.Amount == 12.34m &&
      await db.Users.Where(u => u.Id == user.Id).Select(u => u.WalletBalance).SingleAsync() == 112.34m,
    "mock bank transfer remains immediate");

var unconfigured = new SandboxPaymentService(db, wallet, new SandboxPaymentSettings
{
    ApiOrigin = "https://api.example.test", FrontendOrigin = "https://app.example.test"
}, new HttpClient(new StubHandler(_ => throw new Exception("unconfigured provider must not call network"))));
Check(unconfigured.GetAvailability().Providers.All(p => !p.Enabled), "missing provider keys disable both official sandboxes");
try
{
    await unconfigured.InitiateEsewaAsync(user.Id, 1m);
    throw new Exception("FAIL: unconfigured provider started checkout");
}
catch (AppProblem problem) when (problem.StatusCode == 503)
{
    Check(!await db.PaymentAttempts.AnyAsync(), "unconfigured checkout creates no attempt");
}

const string esewaSecret = "fixture-esewa-sandbox-secret";
var settings = new SandboxPaymentSettings
{
    ApiOrigin = "https://api.example.test",
    FrontendOrigin = "https://app.example.test",
    EsewaSecretKey = esewaSecret,
    KhaltiSecretKey = "fixture-khalti-sandbox-secret"
};
var esewaLookup = "";
var esewaHttpStatus = HttpStatusCode.OK;
var esewaHandler = new StubHandler(request =>
{
    Check(request.RequestUri!.AbsoluteUri.StartsWith(SandboxPaymentService.EsewaStatusEndpoint, StringComparison.Ordinal),
        "eSewa lookup is sent to the official sandbox status host");
    return Task.FromResult(JsonResponse(esewaLookup, esewaHttpStatus));
});
var esewa = new SandboxPaymentService(db, wallet, settings, new HttpClient(esewaHandler));
var esewaForm = await esewa.InitiateEsewaAsync(user.Id, 7.89m);
Check(esewaForm.FormUrl == SandboxPaymentService.EsewaFormEndpoint &&
      esewaForm.Fields["total_amount"] == "7.89" && esewaForm.Fields["product_code"] == "EPAYTEST",
    "eSewa initiation uses the fixed official sandbox form and exact amount");
var esewaAttempt = await db.PaymentAttempts.AsNoTracking().SingleAsync(a => a.Id == esewaForm.AttemptId);
Check(esewaAttempt.Status == PaymentAttemptStatus.Pending && esewaAttempt.AmountPaisa == 789 &&
      esewaAttempt.ProviderReference == esewaAttempt.OrderId && esewaForm.Fields["success_url"].StartsWith("https://api.example.test/"),
    "eSewa attempt persists owner, provider reference, exact paisa, and fixed callback origin");
var expectedRequestSignature = Sign(esewaSecret, "total_amount=7.89,transaction_uuid=" + esewaAttempt.OrderId + ",product_code=EPAYTEST");
Check(esewaForm.Fields["signature"] == expectedRequestSignature, "eSewa form signature covers documented ordered fields");

esewaLookup = JsonSerializer.Serialize(new
{
    product_code = "EPAYTEST", transaction_uuid = esewaAttempt.OrderId, total_amount = 7.89m,
    status = "COMPLETE", ref_id = "ESEWA-RECEIPT-1"
});
var esewaCallback = SignedEsewaCallback(esewaSecret, esewaAttempt.OrderId, "7.89", "COMPLETE", "ESEWA-CODE-1");
var callbackResult = await esewa.HandleEsewaCallbackAsync(esewaCallback);
Check(callbackResult?.Status == PaymentAttemptStatus.Completed, "signed eSewa callback settles only after official status lookup");
db.ChangeTracker.Clear();
Check(await db.Users.Where(u => u.Id == user.Id).Select(u => u.WalletBalance).SingleAsync() == 120.23m &&
      await db.PaymentSettlements.CountAsync(s => s.PaymentAttemptId == esewaAttempt.Id) == 1,
    "verified eSewa payment credits and records one settlement");
await esewa.HandleEsewaCallbackAsync(esewaCallback);
db.ChangeTracker.Clear();
Check(await db.Users.Where(u => u.Id == user.Id).Select(u => u.WalletBalance).SingleAsync() == 120.23m &&
      await db.Deposits.CountAsync(d => d.Method == PaymentMethod.ESewaSandbox) == 1 &&
      await db.LedgerEntries.CountAsync(e => e.ReferenceId == "ESewa-ESEWA-RECEIPT-1") == 1,
    "duplicate eSewa callback cannot duplicate wallet, deposit, or ledger credit");

var redirectForm = await esewa.InitiateEsewaAsync(user.Id, 3.40m);
var redirectAttempt = await db.PaymentAttempts.AsNoTracking().SingleAsync(a => a.Id == redirectForm.AttemptId);
esewaLookup = "not-json";
await esewa.HandleEsewaFailureAsync(redirectAttempt.OrderId);
await esewa.HandleEsewaCallbackAsync(SignedEsewaCallback(esewaSecret, redirectAttempt.OrderId, "3.40", "CANCELED", "ESEWA-CANCEL-1"));
db.ChangeTracker.Clear();
Check(await db.PaymentAttempts.Where(a => a.Id == redirectAttempt.Id).Select(a => a.Status).SingleAsync() == PaymentAttemptStatus.Pending &&
      await db.Users.Where(u => u.Id == user.Id).Select(u => u.WalletBalance).SingleAsync() == 120.23m,
    "unverified eSewa failure and cancel signals leave the payment pending without credit");
esewaLookup = JsonSerializer.Serialize(new
{
    product_code = "EPAYTEST", transaction_uuid = redirectAttempt.OrderId, total_amount = 3.40m,
    status = "COMPLETE", ref_id = "ESEWA-REDIRECT-RECOVERED"
});
await esewa.HandleEsewaCallbackAsync(SignedEsewaCallback(esewaSecret, redirectAttempt.OrderId, "3.40", "COMPLETE", "ESEWA-CANCEL-1"));
await esewa.HandleEsewaFailureAsync(redirectAttempt.OrderId);
await esewa.HandleEsewaFailureAsync(redirectAttempt.OrderId);
await esewa.HandleEsewaCallbackAsync(SignedEsewaCallback(esewaSecret, redirectAttempt.OrderId, "3.40", "CANCELED", "ESEWA-CANCEL-1"));
db.ChangeTracker.Clear();
Check(await db.PaymentAttempts.Where(a => a.Id == redirectAttempt.Id).Select(a => a.Status).SingleAsync() == PaymentAttemptStatus.Completed &&
      await db.Users.Where(u => u.Id == user.Id).Select(u => u.WalletBalance).SingleAsync() == 123.63m &&
      await db.PaymentSettlements.CountAsync(s => s.PaymentAttemptId == redirectAttempt.Id) == 1 &&
      await db.Deposits.CountAsync(d => d.ReferenceId == "ESewa-ESEWA-REDIRECT-RECOVERED") == 1 &&
      await db.LedgerEntries.CountAsync(e => e.ReferenceId == "ESewa-ESEWA-REDIRECT-RECOVERED") == 1,
    "provider-confirmed eSewa completion settles once despite repeated failure and cancel redirects");

var mismatchForm = await esewa.InitiateEsewaAsync(user.Id, 4.25m);
var mismatchAttempt = await db.PaymentAttempts.AsNoTracking().SingleAsync(a => a.Id == mismatchForm.AttemptId);
esewaLookup = JsonSerializer.Serialize(new
{
    product_code = "EPAYTEST", transaction_uuid = mismatchAttempt.OrderId, total_amount = 4.26m,
    status = "COMPLETE", ref_id = "ESEWA-MISMATCH"
});
await esewa.HandleEsewaCallbackAsync(SignedEsewaCallback(esewaSecret, mismatchAttempt.OrderId, "4.25", "COMPLETE", "ESEWA-CODE-2"));
db.ChangeTracker.Clear();
Check(await db.PaymentAttempts.Where(a => a.Id == mismatchAttempt.Id).Select(a => a.Status).SingleAsync() == PaymentAttemptStatus.Failed &&
      await db.Users.Where(u => u.Id == user.Id).Select(u => u.WalletBalance).SingleAsync() == 123.63m,
    "eSewa provider amount mismatch fails closed without credit");

var pendingForm = await esewa.InitiateEsewaAsync(user.Id, 2.50m);
var pendingAttempt = await db.PaymentAttempts.AsNoTracking().SingleAsync(a => a.Id == pendingForm.AttemptId);
esewaLookup = "not-json";
var invalidSignature = SignedEsewaCallback(esewaSecret, pendingAttempt.OrderId, "2.50", "COMPLETE", "ESEWA-CODE-3", corruptSignature: true);
Check(await esewa.HandleEsewaCallbackAsync(invalidSignature) == null, "invalid eSewa callback signature is ignored");
db.ChangeTracker.Clear();
Check(await db.PaymentAttempts.Where(a => a.Id == pendingAttempt.Id).Select(a => a.Status).SingleAsync() == PaymentAttemptStatus.Pending,
    "invalid callback leaves saved attempt pending for later verification");
esewaLookup = JsonSerializer.Serialize(new
{
    product_code = "EPAYTEST", transaction_uuid = pendingAttempt.OrderId, total_amount = 2.50m,
    status = "PENDING", ref_id = (string?)null
});
await esewa.HandleEsewaCallbackAsync(SignedEsewaCallback(esewaSecret, pendingAttempt.OrderId, "2.50", "COMPLETE", "ESEWA-CODE-3"));
db.ChangeTracker.Clear();
Check(await db.PaymentAttempts.Where(a => a.Id == pendingAttempt.Id).Select(a => a.Status).SingleAsync() == PaymentAttemptStatus.Pending &&
      await db.Users.Where(u => u.Id == user.Id).Select(u => u.WalletBalance).SingleAsync() == 123.63m,
    "eSewa pending provider response does not credit virtual money");
esewaLookup = JsonSerializer.Serialize(new
{
    product_code = "EPAYTEST", transaction_uuid = pendingAttempt.OrderId, total_amount = 2.50m,
    status = "COMPLETE", ref_id = "ESEWA-HTTP-ERROR"
});
esewaHttpStatus = HttpStatusCode.InternalServerError;
await esewa.HandleEsewaCallbackAsync(SignedEsewaCallback(esewaSecret, pendingAttempt.OrderId, "2.50", "COMPLETE", "ESEWA-CODE-3"));
esewaHttpStatus = HttpStatusCode.OK;
db.ChangeTracker.Clear();
Check(await db.PaymentAttempts.Where(a => a.Id == pendingAttempt.Id).Select(a => a.Status).SingleAsync() == PaymentAttemptStatus.Pending &&
      await db.Users.Where(u => u.Id == user.Id).Select(u => u.WalletBalance).SingleAsync() == 123.63m,
    "eSewa non-success status response cannot authorize wallet credit");
var timeoutForm = await esewa.InitiateEsewaAsync(user.Id, 1.25m);
var timeoutAttempt = await db.PaymentAttempts.AsNoTracking().SingleAsync(a => a.Id == timeoutForm.AttemptId);
var timedOutEsewa = new SandboxPaymentService(db, wallet, settings,
    new HttpClient(new StubHandler(_ => throw new TaskCanceledException("sandbox timeout"))));
await timedOutEsewa.HandleEsewaCallbackAsync(SignedEsewaCallback(esewaSecret, timeoutAttempt.OrderId, "1.25", "COMPLETE", "ESEWA-CODE-TIMEOUT"));
db.ChangeTracker.Clear();
Check(await db.PaymentAttempts.Where(a => a.Id == timeoutAttempt.Id).Select(a => a.Status).SingleAsync() == PaymentAttemptStatus.Pending &&
      await db.Users.Where(u => u.Id == user.Id).Select(u => u.WalletBalance).SingleAsync() == 123.63m,
    "eSewa status timeout leaves the payment pending without credit");

var khaltiMode = "initiate";
var khaltiPidx = "KHALTI-PIDX-1";
var khaltiAmount = 789L;
var khaltiExpectedInitiationPaisa = 789L;
var khaltiLookupStatus = "Completed";
var khaltiHttpStatus = HttpStatusCode.OK;
var khaltiPaymentHost = SandboxPaymentService.KhaltiPaymentHost;
var khaltiResponse = new StubHandler(async request =>
{
    Check(request.RequestUri!.AbsoluteUri.StartsWith(SandboxPaymentService.KhaltiApiBase, StringComparison.Ordinal),
        "Khalti requests use the official sandbox API base");
    Check(request.Headers.GetValues("Authorization").Single() == "key fixture-khalti-sandbox-secret",
        "Khalti key is sent only in the backend authorization header");
    if (khaltiMode == "initiate")
    {
        using var payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
        Check(payload.RootElement.GetProperty("amount").GetInt64() == khaltiExpectedInitiationPaisa &&
              payload.RootElement.GetProperty("return_url").GetString() == "https://api.example.test/api/payments/khalti/callback" &&
              payload.RootElement.GetProperty("website_url").GetString() == "https://app.example.test",
            "Khalti initiation sends paisa and fixed return origins");
        return JsonResponse(JsonSerializer.Serialize(new { pidx = khaltiPidx, payment_url = $"https://{khaltiPaymentHost}/?pidx={khaltiPidx}" }));
    }
    return JsonResponse(JsonSerializer.Serialize(new
    {
        pidx = khaltiPidx, total_amount = khaltiAmount, status = khaltiLookupStatus,
        transaction_id = "KHALTI-TRANSACTION-1", fee = 0, refunded = false
    }), khaltiHttpStatus);
});
var khalti = new SandboxPaymentService(db, wallet, settings, new HttpClient(khaltiResponse));
var khaltiStart = await khalti.InitiateKhaltiAsync(user.Id, 7.89m);
var khaltiAttempt = await db.PaymentAttempts.AsNoTracking().SingleAsync(a => a.Id == khaltiStart.AttemptId);
Check(khaltiStart.PaymentUrl.StartsWith("https://test-pay.khalti.com/", StringComparison.Ordinal) &&
      khaltiAttempt.AmountPaisa == 789 && khaltiAttempt.ProviderReference == khaltiPidx,
    "Khalti initiation stores exact paisa and returned pidx before checkout");
khaltiMode = "lookup";
var khaltiCallbackResult = await khalti.HandleKhaltiCallbackAsync(khaltiPidx);
Check(khaltiCallbackResult?.Status == PaymentAttemptStatus.Completed, "Khalti callback uses server-side lookup before settlement");
await khalti.HandleKhaltiCallbackAsync(khaltiPidx);
db.ChangeTracker.Clear();
Check(await db.Users.Where(u => u.Id == user.Id).Select(u => u.WalletBalance).SingleAsync() == 131.52m &&
      await db.Deposits.CountAsync(d => d.Method == PaymentMethod.Khalti) == 1 &&
      await db.LedgerEntries.CountAsync(e => e.ReferenceId == "Khalti-KHALTI-TRANSACTION-1") == 1,
    "duplicate Khalti callback credits wallet, deposit, and ledger once");

khaltiMode = "initiate";
khaltiPidx = "KHALTI-PIDX-MISMATCH";
khaltiExpectedInitiationPaisa = 500;
khaltiAmount = 789;
var mismatchKhaltiStart = await khalti.InitiateKhaltiAsync(user.Id, 5m);
khaltiMode = "lookup";
var mismatchKhaltiResult = await khalti.HandleKhaltiCallbackAsync(khaltiPidx);
db.ChangeTracker.Clear();
Check(mismatchKhaltiResult?.Status == PaymentAttemptStatus.Failed &&
      await db.Users.Where(u => u.Id == user.Id).Select(u => u.WalletBalance).SingleAsync() == 131.52m,
    "Khalti lookup amount mismatch fails closed without credit");

khaltiMode = "initiate";
khaltiPidx = "KHALTI-PIDX-CANCELED";
khaltiExpectedInitiationPaisa = 100;
khaltiAmount = 100;
khaltiLookupStatus = "User canceled";
khaltiHttpStatus = HttpStatusCode.BadRequest;
var canceledKhaltiStart = await khalti.InitiateKhaltiAsync(user.Id, 1m);
khaltiMode = "lookup";
var canceledKhaltiResult = await khalti.HandleKhaltiCallbackAsync(khaltiPidx);
db.ChangeTracker.Clear();
Check(canceledKhaltiResult?.Status == PaymentAttemptStatus.Failed &&
      await db.Users.Where(u => u.Id == user.Id).Select(u => u.WalletBalance).SingleAsync() == 131.52m,
    "Khalti canceled lookup never credits wallet");

khaltiMode = "initiate";
khaltiPidx = "KHALTI-PIDX-LIVE-URL";
khaltiExpectedInitiationPaisa = 100;
khaltiLookupStatus = "Pending";
khaltiHttpStatus = HttpStatusCode.OK;
khaltiPaymentHost = "khalti.com";
try
{
    await khalti.InitiateKhaltiAsync(user.Id, 1m);
    throw new Exception("FAIL: Khalti production checkout URL was accepted");
}
catch (AppProblem problem) when (problem.StatusCode == 502)
{
    Console.WriteLine("PASS: production Khalti redirect is blocked in sandbox mode");
}
khaltiPaymentHost = SandboxPaymentService.KhaltiPaymentHost;
Check(await khalti.HandleKhaltiCallbackAsync("UNKNOWN-PIDX") == null, "unknown Khalti pidx cannot identify or credit an attempt");

var otherUser = new User { FullName = "Other fixture", Email = "other-payment-fixture@example.invalid", WalletBalance = 0 };
db.Users.Add(otherUser);
var boundedAttempt = new PaymentAttempt
{
    UserId = user.Id, Provider = PaymentProvider.Khalti, OrderId = "SP-BOUNDED-1", ProviderReference = "KHALTI-PIDX-PENDING",
    AmountPaisa = 1000, Status = PaymentAttemptStatus.Pending
};
var privateAttempt = new PaymentAttempt
{
    UserId = otherUser.Id, Provider = PaymentProvider.Khalti, OrderId = "SP-PRIVATE-1", ProviderReference = "KHALTI-PIDX-PRIVATE",
    AmountPaisa = 1000, Status = PaymentAttemptStatus.Pending
};
db.PaymentAttempts.AddRange(boundedAttempt, privateAttempt);
await db.SaveChangesAsync();
var pendingLookup = new StubHandler(_ => Task.FromResult(JsonResponse(JsonSerializer.Serialize(new
{
    pidx = "KHALTI-PIDX-PENDING", total_amount = 1000, status = "Pending", transaction_id = (string?)null, refunded = false
}))));
var recovering = new SandboxPaymentService(db, wallet, settings, new HttpClient(pendingLookup));
try
{
    await recovering.CheckPaymentAsync(otherUser.Id, boundedAttempt.Id);
    throw new Exception("FAIL: investor could read or check another investor's payment attempt");
}
catch (AppProblem problem) when (problem.StatusCode == 404)
{
    Check(true, "payment recovery is investor-owned");
}
for (var index = 0; index < SandboxPaymentService.MaxStatusChecks; index++)
{
    var result = await recovering.CheckPaymentAsync(user.Id, boundedAttempt.Id);
    Check(result.Status == "Pending", "pending Khalti lookup does not credit wallet");
}
try
{
    await recovering.CheckPaymentAsync(user.Id, boundedAttempt.Id);
    throw new Exception("FAIL: status recheck limit was not enforced");
}
catch (AppProblem problem) when (problem.StatusCode == 429)
{
    Console.WriteLine("PASS: payment status recovery is bounded");
}
var timeoutKhaltiAttempt = new PaymentAttempt
{
    UserId = user.Id, Provider = PaymentProvider.Khalti, OrderId = "SP-KHALTI-TIMEOUT",
    ProviderReference = "KHALTI-PIDX-TIMEOUT", AmountPaisa = 100, Status = PaymentAttemptStatus.Pending
};
db.PaymentAttempts.Add(timeoutKhaltiAttempt);
await db.SaveChangesAsync();
var timedOutKhalti = new SandboxPaymentService(db, wallet, settings,
    new HttpClient(new StubHandler(_ => throw new TaskCanceledException("sandbox timeout"))));
var timeoutCheck = await timedOutKhalti.CheckPaymentAsync(user.Id, timeoutKhaltiAttempt.Id);
db.ChangeTracker.Clear();
Check(timeoutCheck.Status == "Pending" &&
      await db.Users.Where(u => u.Id == user.Id).Select(u => u.WalletBalance).SingleAsync() == 131.52m,
    "Khalti lookup timeout leaves the same attempt pending without credit");


Check(await db.Users.Where(u => u.Id == user.Id).Select(u => u.WalletBalance).SingleAsync() == 131.52m,
    "provider pending status never credits wallet");

var concurrentAttempts = Enumerable.Range(0, 4).Select(index => new PaymentAttempt
{
    UserId = user.Id,
    Provider = index % 2 == 0 ? PaymentProvider.ESewa : PaymentProvider.Khalti,
    OrderId = $"SP-CONCURRENT-{index}",
    ProviderReference = $"CONCURRENT-REF-{index}",
    AmountPaisa = 100,
    Status = PaymentAttemptStatus.Pending
}).ToList();
db.PaymentAttempts.AddRange(concurrentAttempts);
await db.SaveChangesAsync();
var duplicateAttempt = concurrentAttempts[0];
var creditTasks = concurrentAttempts.Select(attempt => Task.Run(async () =>
{
    await using var concurrentDb = new AppDbContext(options);
    var concurrentWallet = new WalletService(concurrentDb);
    await concurrentWallet.CreditProviderPaymentAsync(attempt.Id, $"CONCURRENT-TX-{attempt.Id}");
})).ToList();
creditTasks.AddRange(Enumerable.Range(0, 4).Select(_ => Task.Run(async () =>
{
    await using var concurrentDb = new AppDbContext(options);
    var concurrentWallet = new WalletService(concurrentDb);
    await concurrentWallet.CreditProviderPaymentAsync(duplicateAttempt.Id, $"CONCURRENT-TX-{duplicateAttempt.Id}");
})));
await Task.WhenAll(creditTasks);
db.ChangeTracker.Clear();
Check(await db.Users.Where(u => u.Id == user.Id).Select(u => u.WalletBalance).SingleAsync() == 135.52m &&
      await db.PaymentSettlements.CountAsync(s => concurrentAttempts.Select(a => a.Id).Contains(s.PaymentAttemptId)) == 4,
    "concurrent distinct and repeated settlement calls atomically credit each payment once");

// Rehearse the additive upgrade path against a private database with legacy data already present.
db.ChangeTracker.Clear();
db.Deposits.Add(new Deposit
{
    UserId = user.Id, Amount = 3.21m, Method = PaymentMethod.ESewa,
    Status = DepositStatus.Completed, ReferenceId = "LEGACY-ESEWA-UNKNOWN-PROVENANCE", MadeAt = DateTime.UtcNow
});
await db.SaveChangesAsync();
db.ChangeTracker.Clear();
var oldUserBalance = await db.Users.Where(u => u.Id == user.Id).Select(u => u.WalletBalance).SingleAsync();
var oldDepositCount = await db.Deposits.CountAsync();
await db.Database.ExecuteSqlRawAsync("DROP TABLE IF EXISTS \"PaymentSettlements\"; DROP TABLE IF EXISTS \"PaymentAttempts\";");
await PaymentSchemaUpgrade.EnsureCreatedAsync(db);
db.ChangeTracker.Clear();
var attemptsTable = await db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM information_schema.tables WHERE table_schema = current_schema() AND table_name = 'PaymentAttempts'").SingleAsync();
var settlementsTable = await db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM information_schema.tables WHERE table_schema = current_schema() AND table_name = 'PaymentSettlements'").SingleAsync();
Check(attemptsTable == 1 && settlementsTable == 1 &&
      await db.Users.Where(u => u.Id == user.Id).Select(u => u.WalletBalance).SingleAsync() == oldUserBalance &&
      await db.Deposits.CountAsync() == oldDepositCount &&
      await db.Deposits.AnyAsync(d => d.ReferenceId == "LEGACY-ESEWA-UNKNOWN-PROVENANCE" && d.Method == PaymentMethod.ESewa),
    "additive EnsureCreated upgrade preserves old eSewa and wallet history while adding payment tables");
Console.WriteLine("PASS: isolated payment-provider integration and additive schema rehearsal complete");

static string SignedEsewaCallback(string secret, string orderId, string totalAmount, string status, string transactionCode,
    bool corruptSignature = false)
{
    const string signedNames = "transaction_code,status,total_amount,transaction_uuid,product_code,signed_field_names";
    var fields = new Dictionary<string, string>
    {
        ["transaction_code"] = transactionCode,
        ["status"] = status,
        ["total_amount"] = totalAmount,
        ["transaction_uuid"] = orderId,
        ["product_code"] = "EPAYTEST",
        ["signed_field_names"] = signedNames
    };
    fields["signature"] = Sign(secret, string.Join(",", signedNames.Split(',').Select(name => $"{name}={fields[name]}")));
    if (corruptSignature) fields["signature"] = "not-a-real-signature";
    return Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(fields)));
}

static string Sign(string secret, string message)
{
    using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
    return Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(message)));
}

static HttpResponseMessage JsonResponse(string content, HttpStatusCode status = HttpStatusCode.OK) =>
    new(status) { Content = new StringContent(content, Encoding.UTF8, "application/json") };

static void Check(bool success, string scenario)
{
    if (!success) throw new Exception("FAIL: " + scenario);
    Console.WriteLine("PASS: " + scenario);
}

sealed class StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request);
}
