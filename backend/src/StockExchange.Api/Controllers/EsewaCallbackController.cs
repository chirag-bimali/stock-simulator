using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StockExchange.Application.Services;

namespace StockExchange.Api.Controllers;

/// <summary>
/// eSewa sends the shopper back here after payment, with a Base64 "data" parameter.
/// We verify the signed result, credit the wallet, and send the shopper to their wallet page.
/// </summary>
[ApiController]
[AllowAnonymous]
public class EsewaCallbackController : ControllerBase
{
    private readonly EsewaService _esewa;
    private readonly WalletService _wallet;

    public EsewaCallbackController(EsewaService esewa, WalletService wallet)
    {
        _esewa = esewa;
        _wallet = wallet;
    }

    [HttpGet("/api/investor/wallet/esewa/callback")]
    public async Task<IActionResult> Callback([FromQuery] string? data)
    {
        var walletUrl = _esewa.WalletPageUrl;

        if (string.IsNullOrWhiteSpace(data))
            return Redirect($"{walletUrl}?esewa=failed");

        var result = await _esewa.VerifyCallbackAsync(data);
        if (!result.Ok)
            return Redirect($"{walletUrl}?esewa=failed&reason={Uri.EscapeDataString(result.Message)}");

        // Add the money once (the same transaction id is never credited twice).
        await _wallet.CreditEsewaAsync(result.UserId, result.Amount, result.TransactionUuid, result.TransactionCode);

        return Redirect($"{walletUrl}?esewa=success&amount={EsewaService.FormatAmount(result.Amount)}&ref={Uri.EscapeDataString(result.TransactionUuid)}");
    }
}
