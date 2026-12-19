using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StockExchange.Application.Services;

namespace StockExchange.Api.Controllers;

/// <summary>
/// A small built-in "eSewa test gateway" that speaks the same ePay v2 protocol as eSewa's sandbox:
/// it receives the signed form, shows an eSewa-style checkout page, and sends the shopper back
/// to success_url with the Base64 "data" parameter. No real money ever moves.
/// </summary>
[ApiController]
public class EsewaGatewayController : ControllerBase
{
    private readonly EsewaService _esewa;

    // Payment status by transaction id, used by the status check endpoint.
    private static readonly ConcurrentDictionary<string, string> PaymentStatus = new();

    public EsewaGatewayController(EsewaService esewa)
    {
        _esewa = esewa;
    }

    // ---------- The signed form from our app lands here ----------

    [HttpPost("/api/esewa-gateway/checkout")]
    [AllowAnonymous]
    public IActionResult Checkout()
    {
        var form = Request.Form.ToDictionary(f => f.Key, f => f.Value.ToString());

        // 1. The signature must match the fields we received.
        if (!form.TryGetValue("signed_field_names", out var signedNames) ||
            !form.TryGetValue("signature", out var received) ||
            !form.ContainsKey("total_amount") || !form.ContainsKey("transaction_uuid") || !form.ContainsKey("product_code"))
            return GatewayError("The payment request is incomplete.");

        string expected;
        try { expected = _esewa.SignFields(form, signedNames); }
        catch (KeyNotFoundException) { return GatewayError("The payment request is missing a signed field."); }

        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(received)))
            return GatewayError("The payment signature is not valid.");

        // 2. total_amount must equal the sum of the four amounts, as eSewa requires.
        decimal amount = ReadAmount(form.GetValueOrDefault("amount", "0"));
        decimal tax = ReadAmount(form.GetValueOrDefault("tax_amount", "0"));
        decimal service = ReadAmount(form.GetValueOrDefault("product_service_charge", "0"));
        decimal delivery = ReadAmount(form.GetValueOrDefault("product_delivery_charge", "0"));
        decimal total = ReadAmount(form.GetValueOrDefault("total_amount", "0"));
        if (total <= 0 || total != amount + tax + service + delivery)
            return GatewayError("The total amount does not add up.");

        if (form.GetValueOrDefault("product_code") != _esewa.Settings.ProductCode)
            return GatewayError("Unknown merchant code.");

        return Content(BuildCheckoutPage(form, total), "text/html; charset=utf-8");
    }

    // ---------- The shopper presses "Pay" on the eSewa-style page ----------

    [HttpPost("/api/esewa-gateway/confirm")]
    [AllowAnonymous]
    public IActionResult Confirm()
    {
        var form = Request.Form.ToDictionary(f => f.Key, f => f.Value.ToString());

        // Only the sandbox test credentials are accepted, exactly like eSewa's test portal.
        var esewaId = form.GetValueOrDefault("esewa_id", "").Trim();
        var password = form.GetValueOrDefault("password", "");
        var mpin = form.GetValueOrDefault("mpin", "").Trim();
        var token = form.GetValueOrDefault("token", "").Trim();

        var validId = esewaId is "9806800001" or "9806800002" or "9806800003" or "9806800004" or "9806800005"
            or "9711111111" or "9711111112" or "9711111113";

        if (!validId || password != "Nepal@123" || mpin != "1122" || token != "123456")
            return Content(BuildFailurePage("Those eSewa test details are not correct. Use the sandbox credentials shown on the page."), "text/html; charset=utf-8");

        var transactionUuid = form.GetValueOrDefault("transaction_uuid", "");
        var totalAmount = form.GetValueOrDefault("total_amount", "");
        var successUrl = form.GetValueOrDefault("success_url", "");
        var failureUrl = form.GetValueOrDefault("failure_url", "");

        // Never redirect anywhere except back to our own app.
        if (!IsOurUrl(successUrl) || transactionUuid.Length == 0)
            return GatewayError("The return address is not allowed.");

        if (form.GetValueOrDefault("outcome") == "fail")
            return Redirect(failureUrl.Length > 0 && IsOurUrl(failureUrl) ? failureUrl : _esewa.WalletPageUrl + "?esewa=failed");

        PaymentStatus[transactionUuid] = "COMPLETE";

        // Build the signed Base64 result exactly like eSewa does and send the shopper back with it.
        var data = _esewa.BuildSuccessData(totalAmount, transactionUuid);
        return Redirect($"{successUrl}?data={Uri.EscapeDataString(data)}");
    }

    // ---------- The status check API (mirrors eSewa's transaction status endpoint) ----------

    [HttpGet("/api/payments/esewa/status")]
    [AllowAnonymous]
    public IActionResult Status(
        [FromQuery(Name = "product_code")] string? productCode,
        [FromQuery(Name = "total_amount")] string? totalAmount,
        [FromQuery(Name = "transaction_uuid")] string? transactionUuid)
    {
        var status = transactionUuid != null && PaymentStatus.TryGetValue(transactionUuid, out var known)
            ? known
            : "NOT_FOUND";

        return Ok(new
        {
            product_code = productCode,
            total_amount = totalAmount,
            transaction_uuid = transactionUuid,
            status,
            ref_id = transactionUuid
        });
    }

    // ---------- Helpers ----------

    private bool IsOurUrl(string url) =>
        url.StartsWith(_esewa.BaseUrl, StringComparison.OrdinalIgnoreCase);

    private static decimal ReadAmount(string text)
    {
        decimal.TryParse(text.Replace(",", ""), System.Globalization.NumberStyles.Number,
            System.Globalization.CultureInfo.InvariantCulture, out var value);
        return value;
    }

    private IActionResult GatewayError(string message) =>
        Content(BuildFailurePage(message), "text/html; charset=utf-8");

    private static string Escape(string text) => System.Net.WebUtility.HtmlEncode(text);

    private string BuildCheckoutPage(Dictionary<string, string> form, decimal total)
    {
        var hidden = string.Join("\n", form.Select(pair =>
            $"<input type=\"hidden\" name=\"{Escape(pair.Key)}\" value=\"{Escape(pair.Value)}\" />"));

        var amountText = total.ToString("N2");
        var uuid = Escape(form.GetValueOrDefault("transaction_uuid", ""));

        return $@"<!doctype html>
<html lang=""en"">
<head>
<meta charset=""utf-8"" />
<meta name=""viewport"" content=""width=device-width, initial-scale=1"" />
<title>eSewa - Pay with eSewa</title>
<style>
  * {{ box-sizing: border-box; }}
  body {{ margin: 0; font-family: ui-sans-serif, system-ui, -apple-system, 'Segoe UI', Roboto, sans-serif; background: #f1f5f2; color: #1f2937; }}
  .top {{ background: #60bb46; color: white; padding: 16px 20px; display: flex; align-items: center; justify-content: space-between; }}
  .top b {{ font-size: 22px; letter-spacing: -0.5px; }}
  .top span {{ font-size: 12px; background: rgba(255,255,255,0.2); padding: 4px 10px; border-radius: 999px; }}
  .wrap {{ max-width: 420px; margin: 24px auto; padding: 0 16px; }}
  .card {{ background: white; border-radius: 12px; border: 1px solid #e2e8e3; overflow: hidden; }}
  .head {{ padding: 18px 20px; border-bottom: 1px solid #eef2ee; }}
  .head small {{ color: #6b7280; font-size: 12px; text-transform: uppercase; letter-spacing: .05em; }}
  .head h1 {{ margin: 4px 0 0; font-size: 18px; }}
  .amount {{ padding: 16px 20px; background: #f6fbf4; display: flex; justify-content: space-between; align-items: center; }}
  .amount b {{ font-size: 22px; color: #15803d; }}
  form {{ padding: 20px; }}
  label {{ display: block; font-size: 12px; font-weight: 600; color: #4b5563; margin: 12px 0 4px; }}
  input[type=text], input[type=password] {{ width: 100%; padding: 10px 12px; border: 1px solid #d1d5db; border-radius: 8px; font-size: 14px; }}
  .row {{ display: grid; grid-template-columns: 1fr 1fr; gap: 12px; }}
  .pay {{ width: 100%; margin-top: 18px; background: #60bb46; color: white; border: 0; border-radius: 8px; padding: 12px; font-size: 15px; font-weight: 600; cursor: pointer; }}
  .pay:hover {{ background: #4ea337; }}
  .cancel {{ display: block; text-align: center; margin-top: 12px; color: #6b7280; font-size: 13px; }}
  .note {{ margin: 16px auto; max-width: 420px; padding: 0 16px; font-size: 12px; color: #6b7280; }}
  .note code {{ background: #e5e7eb; padding: 1px 5px; border-radius: 4px; }}
</style>
</head>
<body>
  <div class=""top""><b>eSewa</b><span>Test gateway (sandbox)</span></div>
  <div class=""wrap"">
    <div class=""card"">
      <div class=""head"">
        <small>Merchant</small>
        <h1>Stock Playground</h1>
      </div>
      <div class=""amount"">
        <span>Total payable</span>
        <b>Rs. {amountText}</b>
      </div>
      <form method=""post"" action=""/api/esewa-gateway/confirm"">
        {hidden}
        <label for=""esewa_id"">eSewa ID</label>
        <input id=""esewa_id"" name=""esewa_id"" type=""text"" value=""9806800001"" autocomplete=""off"" />
        <label for=""password"">Password</label>
        <input id=""password"" name=""password"" type=""password"" value=""Nepal@123"" />
        <div class=""row"">
          <div>
            <label for=""mpin"">MPIN</label>
            <input id=""mpin"" name=""mpin"" type=""text"" value=""1122"" autocomplete=""off"" />
          </div>
          <div>
            <label for=""token"">Token</label>
            <input id=""token"" name=""token"" type=""text"" value=""123456"" autocomplete=""off"" />
          </div>
        </div>
        <button class=""pay"" type=""submit"">Pay Rs. {amountText}</button>
        <a class=""cancel"" href=""/investor/wallet?esewa=failed"">Cancel and go back</a>
      </form>
    </div>
  </div>
  <p class=""note"">
    This is a local test gateway that follows eSewa's ePay v2 protocol (signed form, HMAC-SHA256,
    Base64 callback, status check). No real money moves. Transaction: <code>{uuid}</code>.
  </p>
</body>
</html>";
    }

    private string BuildFailurePage(string message)
    {
        return $@"<!doctype html>
<html lang=""en"">
<head>
<meta charset=""utf-8"" />
<meta name=""viewport"" content=""width=device-width, initial-scale=1"" />
<title>eSewa - Payment problem</title>
<style>
  body {{ margin: 0; font-family: ui-sans-serif, system-ui, -apple-system, 'Segoe UI', Roboto, sans-serif; background: #f1f5f2; color: #1f2937; }}
  .top {{ background: #60bb46; color: white; padding: 16px 20px; }}
  .top b {{ font-size: 22px; }}
  .card {{ max-width: 420px; margin: 40px auto; background: white; border: 1px solid #e2e8e3; border-radius: 12px; padding: 24px; }}
  h1 {{ font-size: 18px; margin: 0 0 8px; }}
  p {{ color: #4b5563; font-size: 14px; }}
  a {{ display: inline-block; margin-top: 12px; background: #60bb46; color: white; text-decoration: none; padding: 10px 16px; border-radius: 8px; font-size: 14px; }}
</style>
</head>
<body>
  <div class=""top""><b>eSewa</b></div>
  <div class=""card"">
    <h1>Payment could not be completed</h1>
    <p>{Escape(message)}</p>
    <a href=""/investor/wallet"">Back to wallet</a>
  </div>
</body>
</html>";
    }
}
