using System.Globalization;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StockExchange.Application.Contracts;
using StockExchange.Domain;
using StockExchange.Domain.Entities;
using StockExchange.Domain.Enums;

namespace StockExchange.Application.Services;

/// <summary>Backend-only configuration for the official provider sandboxes and fixed application origins.</summary>
public sealed class SandboxPaymentSettings
{
    public string ApiOrigin { get; set; } = "";
    public string FrontendOrigin { get; set; } = "";
    public string EsewaSecretKey { get; set; } = "";
    public string KhaltiSecretKey { get; set; } = "";

    public bool HasFixedOrigins => IsOrigin(ApiOrigin) && IsOrigin(FrontendOrigin);
    public bool EsewaEnabled => HasFixedOrigins && !string.IsNullOrWhiteSpace(EsewaSecretKey);
    public bool KhaltiEnabled => HasFixedOrigins && !string.IsNullOrWhiteSpace(KhaltiSecretKey);
    public string ApiBase => Origin(ApiOrigin);
    public string FrontendBase => Origin(FrontendOrigin);

    private static bool IsOrigin(string? value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.UserInfo.Length != 0 ||
            !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment) ||
            (uri.AbsolutePath != "/" && uri.AbsolutePath.Length != 0))
            return false;
        return uri.Scheme == Uri.UriSchemeHttps ||
               (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback);
    }

    private static string Origin(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) ? uri.GetLeftPart(UriPartial.Authority).TrimEnd('/') : "";
}

/// <summary>
/// Official eSewa ePay and Khalti KPG-2 sandbox initiation and verification.
/// Production URLs are deliberately not configurable; no network request can fall back to a mock gateway.
/// </summary>
public sealed class SandboxPaymentService
{
    public const string EsewaFormEndpoint = "https://rc-epay.esewa.com.np/api/epay/main/v2/form";
    public const string EsewaStatusEndpoint = "https://rc.esewa.com.np/api/epay/transaction/status/";
    public const string KhaltiApiBase = "https://dev.khalti.com/api/v2/";
    public const string KhaltiPaymentHost = "test-pay.khalti.com";
    public const string EsewaProductCode = "EPAYTEST";
    public const int MaxStatusChecks = 8;

    private static readonly string[] EsewaRequiredSignedFields =
        ["status", "total_amount", "transaction_uuid", "product_code", "transaction_code"];
    private readonly IAppDatabase _db;
    private readonly WalletService _wallet;
    private readonly SandboxPaymentSettings _settings;
    private readonly HttpClient _http;

    public SandboxPaymentService(IAppDatabase db, WalletService wallet, SandboxPaymentSettings settings, HttpClient http)
    {
        _db = db;
        _wallet = wallet;
        _settings = settings;
        _http = http;
    }

    public PaymentProvidersView GetAvailability() => new(
    [
        new PaymentProviderOption("ESewa", _settings.EsewaEnabled,
            _settings.EsewaEnabled ? "Official eSewa ePay sandbox is configured." : "eSewa sandbox is not configured. Ask an administrator to configure the server-side sandbox key and fixed return origins."),
        new PaymentProviderOption("Khalti", _settings.KhaltiEnabled,
            _settings.KhaltiEnabled ? "Official Khalti sandbox is configured." : "Khalti sandbox is not configured. Ask an administrator to configure the server-side sandbox key and fixed return origins.")
    ]);

    public string GetWalletReturnUrl(int? paymentAttemptId) => paymentAttemptId.HasValue
        ? $"{_settings.FrontendBase}/investor/wallet?payment=return&attemptId={paymentAttemptId.Value}"
        : $"{_settings.FrontendBase}/investor/wallet?payment=unknown";

    public async Task<SandboxPaymentForm> InitiateEsewaAsync(int userId, decimal amount)
    {
        EnsureEnabled(PaymentProvider.ESewa);
        var paisa = ToPaisa(amount);
        var orderId = NewOrderId();
        var attempt = await CreateAttemptAsync(userId, PaymentProvider.ESewa, orderId, orderId, paisa);
        var formattedAmount = FormatPaisa(paisa);
        var failureUrl = $"{_settings.ApiBase}/api/payments/esewa/failure?orderId={Uri.EscapeDataString(orderId)}";
        var fields = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["amount"] = formattedAmount,
            ["tax_amount"] = "0",
            ["total_amount"] = formattedAmount,
            ["transaction_uuid"] = orderId,
            ["product_code"] = EsewaProductCode,
            ["product_service_charge"] = "0",
            ["product_delivery_charge"] = "0",
            ["success_url"] = $"{_settings.ApiBase}/api/payments/esewa/callback",
            ["failure_url"] = failureUrl,
            ["signed_field_names"] = "total_amount,transaction_uuid,product_code"
        };
        fields["signature"] = SignFields(fields, fields["signed_field_names"], _settings.EsewaSecretKey);
        return new SandboxPaymentForm(attempt.Id, EsewaFormEndpoint, fields);
    }

    public async Task<SandboxPaymentRedirect> InitiateKhaltiAsync(int userId, decimal amount)
    {
        EnsureEnabled(PaymentProvider.Khalti);
        var paisa = ToPaisa(amount);
        var attempt = await CreateAttemptAsync(userId, PaymentProvider.Khalti, NewOrderId(), null, paisa);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{KhaltiApiBase}epayment/initiate/");
        request.Headers.TryAddWithoutValidation("Authorization", $"key {_settings.KhaltiSecretKey.Trim()}");
        request.Content = JsonContent.Create(new
        {
            return_url = $"{_settings.ApiBase}/api/payments/khalti/callback",
            website_url = _settings.FrontendBase,
            amount = paisa,
            purchase_order_id = attempt.OrderId,
            purchase_order_name = "Virtual wallet top-up"
        });

        try
        {
            using var response = await _http.SendAsync(request);
            var body = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode || !TryReadKhaltiInitiation(body, out var pidx, out var paymentUrl))
            {
                await MarkFailedAsync(attempt.Id);
                throw new AppProblem("Khalti sandbox could not start this payment. No money was added.", 502);
            }
            if (!IsSandboxPaymentUrl(paymentUrl))
            {
                await MarkFailedAsync(attempt.Id);
                throw new AppProblem("Khalti returned a payment address outside its sandbox. No money was added.", 502);
            }

            attempt.ProviderReference = pidx;
            attempt.UpdatedAt = BusinessClock.UtcNow;
            await _db.SaveChangesAsync();
            return new SandboxPaymentRedirect(attempt.Id, paymentUrl);
        }
        catch (AppProblem)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            await MarkFailedAsync(attempt.Id);
            throw new AppProblem("Khalti sandbox did not confirm checkout initiation. No money was added.", 503);
        }
    }

    /// <summary>Accepts a browser callback only as a signal; final credit always uses provider status lookup.</summary>
    public async Task<PaymentAttempt?> HandleKhaltiCallbackAsync(string? pidx)
    {
        if (string.IsNullOrWhiteSpace(pidx) || pidx.Length > 128)
            return null;
        var attempt = await _db.PaymentAttempts.FirstOrDefaultAsync(a =>
            a.Provider == PaymentProvider.Khalti && a.ProviderReference == pidx);
        if (attempt == null)
            return null;
        await VerifyKhaltiAttemptAsync(attempt);
        return await _db.PaymentAttempts.AsNoTracking().SingleAsync(a => a.Id == attempt.Id);
    }

    public async Task<PaymentAttempt?> HandleEsewaCallbackAsync(string? data)
    {
        if (string.IsNullOrWhiteSpace(data) || data.Length > 8192 || !TryReadEsewaCallback(data, out var payload))
            return null;
        var orderId = payload.GetValueOrDefault("transaction_uuid", "");
        var attempt = await _db.PaymentAttempts.FirstOrDefaultAsync(a =>
            a.Provider == PaymentProvider.ESewa && a.OrderId == orderId);
        if (attempt == null)
            return null;
        if (payload.GetValueOrDefault("product_code") == EsewaProductCode &&
            TryReadPaisa(payload.GetValueOrDefault("total_amount", ""), out var callbackPaisa) &&
            callbackPaisa == attempt.AmountPaisa)
        {
            // A signed browser return is only a signal; every terminal state comes from provider lookup.
            await VerifyEsewaAttemptAsync(attempt);
        }
        return await _db.PaymentAttempts.AsNoTracking().SingleAsync(a => a.Id == attempt.Id);
    }

    public async Task<PaymentAttempt?> HandleEsewaFailureAsync(string? orderId)
    {
        if (string.IsNullOrWhiteSpace(orderId) || orderId.Length > 80)
            return null;
        var attempt = await _db.PaymentAttempts.FirstOrDefaultAsync(a =>
            a.Provider == PaymentProvider.ESewa && a.OrderId == orderId);
        if (attempt == null)
            return null;
        // The failure URL is a browser redirect, not authoritative payment status.
        return await _db.PaymentAttempts.AsNoTracking().SingleAsync(a => a.Id == attempt.Id);
    }

    public async Task<PaymentCheckResult> CheckPaymentAsync(int userId, int paymentAttemptId)
    {
        var attempt = await _db.PaymentAttempts.AsNoTracking()
            .SingleOrDefaultAsync(a => a.Id == paymentAttemptId && a.UserId == userId)
            ?? throw new AppProblem("Payment attempt not found.", 404);
        if (attempt.Status != PaymentAttemptStatus.Pending)
            return ToCheckResult(attempt, "This payment attempt is already settled or closed.");

        EnsureEnabled(attempt.Provider);
        var reserved = await ReserveStatusCheckAsync(userId, paymentAttemptId);
        if (reserved.Status != PaymentAttemptStatus.Pending)
            return ToCheckResult(reserved, "This payment attempt is already settled or closed.");
        if (reserved.Provider == PaymentProvider.ESewa)
            await VerifyEsewaAttemptAsync(reserved);
        else
            await VerifyKhaltiAttemptAsync(reserved);

        var latest = await _db.PaymentAttempts.AsNoTracking().SingleAsync(a => a.Id == paymentAttemptId);
        var message = latest.Status switch
        {
            PaymentAttemptStatus.Completed => "Provider confirmed payment. Virtual funds were added.",
            PaymentAttemptStatus.Failed => "Provider confirmed this payment did not complete. No money was added.",
            _ => "Payment is still pending or the provider could not be reached. No money was added; you can check again."
        };
        return ToCheckResult(latest, message);
    }

    public async Task<PaymentAttemptView> GetAttemptAsync(int userId, int paymentAttemptId)
    {
        var attempt = await _db.PaymentAttempts.AsNoTracking()
            .SingleOrDefaultAsync(a => a.Id == paymentAttemptId && a.UserId == userId)
            ?? throw new AppProblem("Payment attempt not found.", 404);
        return WalletService.ToAttemptView(attempt, MaxStatusChecks);
    }

    public async Task<List<PaymentAttemptView>> GetOpenAttemptsAsync(int userId) =>
        (await _wallet.GetOpenPaymentAttemptsAsync(userId))
        .Select(a => WalletService.ToAttemptView(a, MaxStatusChecks)).ToList();

    private Task<PaymentAttempt> CreateAttemptAsync(int userId, PaymentProvider provider, string orderId,
        string? providerReference, long amountPaisa) => _db.InTransactionAsync(async () =>
    {
        await _db.LockWalletAsync(userId);
        var automated = await _db.Users.Where(u => u.Id == userId).Select(u => (bool?)u.IsAutomated).SingleOrDefaultAsync()
            ?? throw new AppProblem("User not found.", 404);
        if (automated) throw new AppProblem("An admin must fund this automated investor.", 403);
        var now = BusinessClock.UtcNow;
        var attempt = new PaymentAttempt
        {
            UserId = userId,
            Provider = provider,
            OrderId = orderId,
            ProviderReference = providerReference,
            AmountPaisa = amountPaisa,
            Status = PaymentAttemptStatus.Pending,
            CreatedAt = now,
            UpdatedAt = now
        };
        _db.PaymentAttempts.Add(attempt);
        await _db.SaveChangesAsync();
        return attempt;
    });

    private async Task<PaymentAttempt> ReserveStatusCheckAsync(int userId, int paymentAttemptId)
    {
        PaymentAttempt? reserved = null;
        await _db.InTransactionAsync(async () =>
        {
            await _db.LockPaymentAttemptAsync(paymentAttemptId);
            var attempt = await _db.PaymentAttempts.SingleOrDefaultAsync(a => a.Id == paymentAttemptId && a.UserId == userId)
                          ?? throw new AppProblem("Payment attempt not found.", 404);
            if (attempt.Status != PaymentAttemptStatus.Pending)
            {
                reserved = attempt;
                return true;
            }
            if (attempt.StatusCheckCount >= MaxStatusChecks)
                throw new AppProblem("This payment reached its status-check limit. Contact support before retrying.", 429);
            attempt.StatusCheckCount++;
            attempt.LastCheckedAt = BusinessClock.UtcNow;
            attempt.UpdatedAt = attempt.LastCheckedAt.Value;
            await _db.SaveChangesAsync();
            reserved = attempt;
            return true;
        });
        return reserved!;
    }

    private async Task VerifyEsewaAttemptAsync(PaymentAttempt attempt)
    {
        try
        {
            var url = $"{EsewaStatusEndpoint}?product_code={EsewaProductCode}" +
                      $"&total_amount={Uri.EscapeDataString(FormatPaisa(attempt.AmountPaisa))}" +
                      $"&transaction_uuid={Uri.EscapeDataString(attempt.OrderId)}";
            using var response = await _http.GetAsync(url);
            if (!response.IsSuccessStatusCode)
                return;
            var body = await response.Content.ReadAsStringAsync();
            if (!TryReadEsewaLookup(body, out var lookup))
                return;
            if (lookup.ProductCode != EsewaProductCode || lookup.OrderId != attempt.OrderId ||
                !TryReadPaisa(lookup.TotalAmount, out var paidPaisa) || paidPaisa != attempt.AmountPaisa)
            {
                await MarkFailedAsync(attempt.Id);
                return;
            }
            if (string.Equals(lookup.Status, "COMPLETE", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrWhiteSpace(lookup.Receipt))
                    await _wallet.CreditProviderPaymentAsync(attempt.Id, lookup.Receipt);
                return;
            }
            if (IsTerminalEsewaStatus(lookup.Status))
                await MarkFailedAsync(attempt.Id);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            // No provider response means no credit; keep the attempt pending for an investor-owned recheck.
        }
    }

    private async Task VerifyKhaltiAttemptAsync(PaymentAttempt attempt)
    {
        if (string.IsNullOrWhiteSpace(attempt.ProviderReference))
            return;
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{KhaltiApiBase}epayment/lookup/");
        request.Headers.TryAddWithoutValidation("Authorization", $"key {_settings.KhaltiSecretKey.Trim()}");
        request.Content = JsonContent.Create(new { pidx = attempt.ProviderReference });
        try
        {
            using var response = await _http.SendAsync(request);
            var body = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
            {
                if (TryReadKhaltiLookup(body, out var failedLookup) &&
                    failedLookup.Pidx == attempt.ProviderReference && IsTerminalKhaltiStatus(failedLookup.Status))
                    await MarkFailedAsync(attempt.Id);
                return;
            }
            if (!TryReadKhaltiLookup(body, out var lookup))
                return;
            if (lookup.Pidx != attempt.ProviderReference ||
                (lookup.AmountPaisa.HasValue && lookup.AmountPaisa.Value != attempt.AmountPaisa))
            {
                await MarkFailedAsync(attempt.Id);
                return;
            }
            if (string.Equals(lookup.Status, "Completed", StringComparison.OrdinalIgnoreCase))
            {
                if (lookup.AmountPaisa == attempt.AmountPaisa && !lookup.Refunded &&
                    !string.IsNullOrWhiteSpace(lookup.TransactionId))
                    await _wallet.CreditProviderPaymentAsync(attempt.Id, lookup.TransactionId);
                else
                    await MarkFailedAsync(attempt.Id);
                return;
            }
            if (IsTerminalKhaltiStatus(lookup.Status))
                await MarkFailedAsync(attempt.Id);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            // Timeouts and unreadable responses never settle money and leave the attempt recoverable.
        }
    }

    private async Task MarkFailedAsync(int paymentAttemptId)
    {
        await _db.InTransactionAsync(async () =>
        {
            await _db.LockPaymentAttemptAsync(paymentAttemptId);
            var attempt = await _db.PaymentAttempts.SingleOrDefaultAsync(a => a.Id == paymentAttemptId);
            if (attempt != null && attempt.Status == PaymentAttemptStatus.Pending)
            {
                attempt.Status = PaymentAttemptStatus.Failed;
                attempt.UpdatedAt = BusinessClock.UtcNow;
                await _db.SaveChangesAsync();
            }
            return true;
        });
    }

    private void EnsureEnabled(PaymentProvider provider)
    {
        var enabled = provider == PaymentProvider.ESewa ? _settings.EsewaEnabled : _settings.KhaltiEnabled;
        if (!enabled)
            throw new AppProblem($"{ProviderName(provider)} sandbox is not configured. Nothing was charged or added to your wallet.", 503);
    }

    private static long ToPaisa(decimal amount)
    {
        if (amount <= 0)
            throw new AppProblem("Amount must be greater than zero.");
        if (amount > Input.MaxMoney)
            throw new AppProblem("Provider payment amount is too large.");
        var paisa = amount * 100m;
        if (decimal.Truncate(paisa) != paisa || paisa < 1 || paisa > long.MaxValue)
            throw new AppProblem("Provider payment amount must be a positive exact number of paisa (at most two decimal places).");
        return decimal.ToInt64(paisa);
    }

    private static bool TryReadPaisa(string text, out long paisa)
    {
        paisa = 0;
        if (!decimal.TryParse(text.Replace(",", ""), NumberStyles.Number, CultureInfo.InvariantCulture, out var amount) ||
            amount <= 0 || amount > long.MaxValue / 100m)
            return false;
        var minor = amount * 100m;
        if (decimal.Truncate(minor) != minor || minor > long.MaxValue)
            return false;
        paisa = decimal.ToInt64(minor);
        return true;
    }

    private static string FormatPaisa(long paisa) =>
        (paisa / 100m).ToString("0.00", CultureInfo.InvariantCulture);

    private static string NewOrderId() => $"SP-{Guid.NewGuid():N}";

    private static string SignFields(IReadOnlyDictionary<string, string> fields, string signedFieldNames, string secret)
    {
        var names = signedFieldNames.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var message = string.Join(",", names.Select(name => $"{name}={fields[name]}"));
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        return Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(message)));
    }

    private bool TryReadEsewaCallback(string data, out Dictionary<string, string> payload)
    {
        payload = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            var json = Encoding.UTF8.GetString(Convert.FromBase64String(data));
            using var document = JsonDocument.Parse(json);
            foreach (var property in document.RootElement.EnumerateObject())
                if (!payload.TryAdd(property.Name, property.Value.ValueKind == JsonValueKind.String
                        ? property.Value.GetString() ?? ""
                        : property.Value.ToString()))
                    return false;
            if (!payload.TryGetValue("signature", out var received) ||
                !payload.TryGetValue("signed_field_names", out var signedFieldNames))
                return false;
            var names = signedFieldNames.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (names.Distinct(StringComparer.Ordinal).Count() != names.Length ||
                EsewaRequiredSignedFields.Any(required => !names.Contains(required, StringComparer.Ordinal)) ||
                !names.Contains("signed_field_names", StringComparer.Ordinal))
                return false;
            var signatureInput = new Dictionary<string, string>(payload, StringComparer.Ordinal);
            signatureInput.Remove("signature");
            var expected = SignFields(signatureInput, signedFieldNames, _settings.EsewaSecretKey);
            return FixedTimeBase64Equals(expected, received);
        }
        catch (Exception ex) when (ex is FormatException or JsonException or KeyNotFoundException or ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    private static bool TryReadEsewaLookup(string body, out EsewaLookup lookup)
    {
        lookup = default;
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            lookup = new EsewaLookup(ReadString(root, "product_code"), ReadString(root, "transaction_uuid"),
                ReadString(root, "total_amount"), ReadString(root, "status"), ReadString(root, "ref_id"));
            return true;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    private static bool TryReadKhaltiInitiation(string body, out string pidx, out string paymentUrl)
    {
        pidx = "";
        paymentUrl = "";
        try
        {
            using var doc = JsonDocument.Parse(body);
            pidx = ReadString(doc.RootElement, "pidx");
            paymentUrl = ReadString(doc.RootElement, "payment_url");
            return pidx.Length is > 0 and <= 128 && paymentUrl.Length > 0;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    private static bool TryReadKhaltiLookup(string body, out KhaltiLookup lookup)
    {
        lookup = default;
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var amountText = ReadString(root, "total_amount");
            long? amount = long.TryParse(amountText, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
            var refunded = root.TryGetProperty("refunded", out var refundedElement) &&
                           refundedElement.ValueKind == JsonValueKind.True;
            lookup = new KhaltiLookup(ReadString(root, "pidx"), amount, ReadString(root, "status"),
                ReadString(root, "transaction_id"), refunded);
            return lookup.Pidx.Length > 0 && lookup.Status.Length > 0;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    private static string ReadString(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value))
            return "";
        return value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : value.ToString();
    }

    private static bool FixedTimeBase64Equals(string expected, string received)
    {
        try
        {
            var expectedBytes = Convert.FromBase64String(expected);
            var receivedBytes = Convert.FromBase64String(received);
            return expectedBytes.Length == receivedBytes.Length && CryptographicOperations.FixedTimeEquals(expectedBytes, receivedBytes);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static bool IsSandboxPaymentUrl(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
        string.Equals(uri.Host, KhaltiPaymentHost, StringComparison.OrdinalIgnoreCase) &&
        uri.UserInfo.Length == 0 && string.IsNullOrEmpty(uri.Fragment);

    private static bool IsTerminalEsewaStatus(string status) =>
        status.Equals("FAILED", StringComparison.OrdinalIgnoreCase) ||
        status.Equals("CANCELED", StringComparison.OrdinalIgnoreCase) ||
        status.Equals("CANCELLED", StringComparison.OrdinalIgnoreCase) ||
        status.Equals("NOT_FOUND", StringComparison.OrdinalIgnoreCase) ||
        status.Equals("REFUNDED", StringComparison.OrdinalIgnoreCase) ||
        status.Equals("FULL_REFUND", StringComparison.OrdinalIgnoreCase) ||
        status.Equals("PARTIAL_REFUND", StringComparison.OrdinalIgnoreCase);

    private static bool IsTerminalKhaltiStatus(string status) =>
        status.Equals("Failed", StringComparison.OrdinalIgnoreCase) ||
        status.Equals("Canceled", StringComparison.OrdinalIgnoreCase) ||
        status.Equals("User canceled", StringComparison.OrdinalIgnoreCase) ||
        status.Equals("Expired", StringComparison.OrdinalIgnoreCase) ||
        status.Equals("Refunded", StringComparison.OrdinalIgnoreCase) ||
        status.Equals("Partially refunded", StringComparison.OrdinalIgnoreCase);

    private static string ProviderName(PaymentProvider provider) =>
        provider == PaymentProvider.ESewa ? "eSewa" : "Khalti";

    private static PaymentCheckResult ToCheckResult(PaymentAttempt attempt, string message) =>
        new(attempt.Id, ProviderName(attempt.Provider), attempt.AmountPaisa / 100m, attempt.Status.ToString(), message);

    private readonly record struct EsewaLookup(string ProductCode, string OrderId, string TotalAmount, string Status, string Receipt);
    private readonly record struct KhaltiLookup(string Pidx, long? AmountPaisa, string Status, string TransactionId, bool Refunded);
}
