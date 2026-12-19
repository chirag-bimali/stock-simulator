using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace StockExchange.Application.Services;

/// <summary>
/// Settings for the eSewa ePay v2 integration.
/// The defaults are eSewa's public sandbox values (product code EPAYTEST and the sandbox secret key).
/// </summary>
public class EsewaSettings
{
    public string ProductCode { get; set; } = "EPAYTEST";
    public string SecretKey { get; set; } = "8gBm/:&EnhH.1/q";

    /// <summary>Public address of this app, used to build the return URLs eSewa sends the shopper back to.</summary>
    public string BaseUrl { get; set; } = "https://stock.lumoora.me";

    /// <summary>Where the signed payment form is posted. Empty = the built-in eSewa test gateway.</summary>
    public string FormUrl { get; set; } = "";

    /// <summary>Where payment status is checked. Empty = the built-in status endpoint.</summary>
    public string StatusUrl { get; set; } = "";
}

/// <summary>The signed form fields the shopper's browser must POST to eSewa.</summary>
public record EsewaPaymentForm(string FormUrl, Dictionary<string, string> Fields);

/// <summary>The result of checking the data eSewa sends back after a payment.</summary>
public record EsewaCallbackResult(bool Ok, int UserId, decimal Amount, string TransactionUuid, string TransactionCode, string Message);

/// <summary>
/// The eSewa ePay v2 payment flow, built from eSewa's developer documentation:
///  1. Build a form with amount, tax_amount, total_amount, transaction_uuid, product_code,
///     product_service_charge, product_delivery_charge, success_url, failure_url.
///  2. Sign "total_amount=..,transaction_uuid=..,product_code=.." with HMAC-SHA256 (Base64) using the secret key.
///  3. eSewa sends the shopper back to success_url with a Base64 "data" parameter holding a signed JSON result.
///  4. Rebuild the signature from signed_field_names, compare it, check status and amount, confirm via the status API.
/// </summary>
public class EsewaService
{
    public const string RequestSignedFields = "total_amount,transaction_uuid,product_code";
    public const string ResponseSignedFields = "transaction_code,status,total_amount,transaction_uuid,product_code,signed_field_names";

    private readonly EsewaSettings _settings;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };

    public EsewaService(EsewaSettings settings)
    {
        _settings = settings;
    }

    public EsewaSettings Settings => _settings;

    public string BaseUrl => _settings.BaseUrl.TrimEnd('/');

    /// <summary>The eSewa form address. By default it is our built-in test gateway speaking the same protocol.</summary>
    public string FormUrl => string.IsNullOrWhiteSpace(_settings.FormUrl)
        ? $"{BaseUrl}/api/esewa-gateway/checkout"
        : _settings.FormUrl;

    /// <summary>The eSewa status check address. By default our built-in endpoint.</summary>
    public string StatusUrl => string.IsNullOrWhiteSpace(_settings.StatusUrl)
        ? $"{BaseUrl}/api/payments/esewa/status"
        : _settings.StatusUrl;

    public string CallbackUrl => $"{BaseUrl}/api/investor/wallet/esewa/callback";

    public string WalletPageUrl => $"{BaseUrl}/investor/wallet";

    /// <summary>Builds the signed ePay v2 form for a wallet top-up of the given amount.</summary>
    public EsewaPaymentForm BuildPaymentForm(int userId, decimal amount)
    {
        var total = FormatAmount(amount);
        var random = Convert.ToHexString(RandomNumberGenerator.GetBytes(3)).ToLowerInvariant();
        var transactionUuid = $"SP-{userId}-{DateTime.UtcNow:yyyyMMddHHmmss}-{random}";

        var fields = new Dictionary<string, string>
        {
            ["amount"] = total,
            ["tax_amount"] = "0",
            ["total_amount"] = total,
            ["transaction_uuid"] = transactionUuid,
            ["product_code"] = _settings.ProductCode,
            ["product_service_charge"] = "0",
            ["product_delivery_charge"] = "0",
            ["success_url"] = CallbackUrl,
            ["failure_url"] = $"{WalletPageUrl}?esewa=failed",
            ["signed_field_names"] = RequestSignedFields
        };
        fields["signature"] = SignFields(fields, RequestSignedFields);

        return new EsewaPaymentForm(FormUrl, fields);
    }

    /// <summary>Builds a signed success payload exactly the way eSewa returns it (Base64 JSON in the "data" parameter).</summary>
    public string BuildSuccessData(string totalAmount, string transactionUuid)
    {
        var transactionCode = "00" + Convert.ToHexString(RandomNumberGenerator.GetBytes(3)).ToUpperInvariant();
        var fields = new Dictionary<string, string>
        {
            ["transaction_code"] = transactionCode,
            ["status"] = "COMPLETE",
            ["total_amount"] = totalAmount,
            ["transaction_uuid"] = transactionUuid,
            ["product_code"] = _settings.ProductCode,
            ["signed_field_names"] = ResponseSignedFields
        };
        fields["signature"] = SignFields(fields, ResponseSignedFields);
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(fields)));
    }

    /// <summary>Signs the named fields: "name=value,name=value" in the listed order, HMAC-SHA256, Base64.</summary>
    public string SignFields(IReadOnlyDictionary<string, string> fields, string signedFieldNames)
    {
        var names = signedFieldNames.Split(',').Select(n => n.Trim()).Where(n => n.Length > 0);
        var message = string.Join(",", names.Select(name => $"{name}={fields[name]}"));
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(_settings.SecretKey));
        return Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(message)));
    }

    /// <summary>
    /// Checks the Base64 data eSewa sends to success_url: decodes it, verifies the signature,
    /// checks the status is COMPLETE, reads the amount and who the payment belongs to,
    /// then confirms with eSewa's status check API.
    /// </summary>
    public async Task<EsewaCallbackResult> VerifyCallbackAsync(string dataBase64)
    {
        Dictionary<string, string> payload;
        try
        {
            var json = Encoding.UTF8.GetString(Convert.FromBase64String(dataBase64));
            using var document = JsonDocument.Parse(json);
            payload = document.RootElement.EnumerateObject()
                .ToDictionary(p => p.Name, p => p.Value.ValueKind == JsonValueKind.String
                    ? p.Value.GetString() ?? ""
                    : p.Value.ToString());
        }
        catch (Exception)
        {
            return Fail("The payment response could not be read.");
        }

        if (!payload.TryGetValue("signature", out var receivedSignature) ||
            !payload.TryGetValue("signed_field_names", out var signedFieldNames))
            return Fail("The payment response is missing its signature.");

        var names = signedFieldNames.Split(',').Select(n => n.Trim()).ToArray();
        foreach (var must in new[] { "status", "total_amount", "transaction_uuid", "product_code" })
        {
            if (!names.Contains(must)) return Fail("The payment response does not cover the required fields.");
        }

        // 1. Rebuild the signature from the fields eSewa listed, using the values exactly as received.
        string expected;
        try
        {
            expected = SignFields(payload, signedFieldNames);
        }
        catch (KeyNotFoundException)
        {
            return Fail("The payment response is missing a signed field.");
        }

        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(receivedSignature)))
            return Fail("The payment signature is not valid.");

        // 2. The payment must be complete and for our merchant account.
        if (payload.GetValueOrDefault("status") != "COMPLETE")
            return Fail("The payment was not completed.");
        if (payload.GetValueOrDefault("product_code") != _settings.ProductCode)
            return Fail("The payment is for a different merchant.");

        // 3. Who is it for, and how much? The transaction id looks like SP-<userId>-<time>-<random>.
        var transactionUuid = payload.GetValueOrDefault("transaction_uuid", "");
        var parts = transactionUuid.Split('-');
        if (parts.Length < 3 || parts[0] != "SP" || !int.TryParse(parts[1], out var userId))
            return Fail("The payment does not belong to a known wallet.");

        var amountText = payload.GetValueOrDefault("total_amount", "").Replace(",", "");
        if (!decimal.TryParse(amountText, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount) || amount <= 0)
            return Fail("The payment amount could not be read.");

        // 4. Confirm with the status check API, as eSewa recommends before trusting a payment.
        var statusOk = await CheckStatusAsync(transactionUuid, amountText);
        if (statusOk == false)
            return Fail("eSewa says this payment is not complete.");

        return new EsewaCallbackResult(true, userId, amount, transactionUuid,
            payload.GetValueOrDefault("transaction_code", ""), "Payment verified.");
    }

    /// <summary>
    /// Calls the eSewa transaction status endpoint.
    /// Returns true when eSewa confirms COMPLETE, false when it clearly says otherwise,
    /// and null when the status service could not be reached (the signed response is still trusted then).
    /// </summary>
    public async Task<bool?> CheckStatusAsync(string transactionUuid, string totalAmount)
    {
        try
        {
            var url = $"{StatusUrl}?product_code={Uri.EscapeDataString(_settings.ProductCode)}" +
                      $"&total_amount={Uri.EscapeDataString(totalAmount)}&transaction_uuid={Uri.EscapeDataString(transactionUuid)}";
            using var response = await Http.GetAsync(url);
            if (!response.IsSuccessStatusCode) return null;
            var text = await response.Content.ReadAsStringAsync();
            using var document = JsonDocument.Parse(text);
            if (!document.RootElement.TryGetProperty("status", out var status)) return null;
            return string.Equals(status.GetString(), "COMPLETE", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return null;   // status service unreachable
        }
    }

    public static string FormatAmount(decimal amount) =>
        amount.ToString("0.00", CultureInfo.InvariantCulture);

    private static EsewaCallbackResult Fail(string message) =>
        new(false, 0, 0, "", "", message);
}
