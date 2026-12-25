using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StockExchange.Api;
using StockExchange.Application.Contracts;
using StockExchange.Application.Services;
using StockExchange.Domain.Entities;

namespace StockExchange.Api.Controllers;

[ApiController]
public sealed class WalletPaymentsController : ControllerBase
{
    private readonly SandboxPaymentService _payments;

    public WalletPaymentsController(SandboxPaymentService payments)
    {
        _payments = payments;
    }

    [Authorize]
    [HttpGet("/api/investor/wallet/payment-providers")]
    public PaymentProvidersView Providers() => _payments.GetAvailability();

    [Authorize]
    [HttpGet("/api/investor/wallet/payment-attempts")]
    public async Task<List<PaymentAttemptView>> Attempts() =>
        await _payments.GetOpenAttemptsAsync(User.GetUserId());

    [Authorize]
    [HttpGet("/api/investor/wallet/payment-attempts/{attemptId:int}")]
    public async Task<PaymentAttemptView> Attempt(int attemptId) =>
        await _payments.GetAttemptAsync(User.GetUserId(), attemptId);

    [Authorize]
    [HttpPost("/api/investor/wallet/payment-attempts/{attemptId:int}/check")]
    public async Task<PaymentCheckResult> Check(int attemptId) =>
        await _payments.CheckPaymentAsync(User.GetUserId(), attemptId);

    [Authorize]
    [HttpPost("/api/investor/wallet/esewa/initiate")]
    public async Task<SandboxPaymentForm> StartEsewa(EsewaInitiateRequest request) =>
        await _payments.InitiateEsewaAsync(User.GetUserId(), request.Amount);

    [Authorize]
    [HttpPost("/api/investor/wallet/khalti/initiate")]
    public async Task<SandboxPaymentRedirect> StartKhalti(KhaltiInitiateRequest request) =>
        await _payments.InitiateKhaltiAsync(User.GetUserId(), request.Amount);

    [AllowAnonymous]
    [HttpGet("/api/payments/esewa/callback")]
    public async Task<IActionResult> EsewaCallback([FromQuery] string? data) =>
        ReturnToWallet(await _payments.HandleEsewaCallbackAsync(data));

    [AllowAnonymous]
    [HttpGet("/api/payments/esewa/failure")]
    public async Task<IActionResult> EsewaFailure([FromQuery] string? orderId) =>
        ReturnToWallet(await _payments.HandleEsewaFailureAsync(orderId));

    [AllowAnonymous]
    [HttpGet("/api/payments/khalti/callback")]
    public async Task<IActionResult> KhaltiCallback([FromQuery] string? pidx)
    {
        var attempt = await _payments.HandleKhaltiCallbackAsync(pidx);
        return ReturnToWallet(attempt);
    }

    private IActionResult ReturnToWallet(PaymentAttempt? attempt) =>
        Redirect(_payments.GetWalletReturnUrl(attempt?.Id));
}
