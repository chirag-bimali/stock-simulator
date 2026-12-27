using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StockExchange.Api;
using StockExchange.Application;
using StockExchange.Application.Contracts;
using StockExchange.Application.Services;

namespace StockExchange.Api.Controllers;

/// <summary>The admin's area: everything. Manage stocks, users and settings.</summary>
[ApiController]
[Route("api/admin")]
[Authorize]
public class AdminController : ControllerBase
{
    private readonly AdminService _admin;
    private readonly FictionalExpansionService _expansion;

    public AdminController(AdminService admin, FictionalExpansionService expansion)
    {
        _admin = admin;
        _expansion = expansion;
    }

    private void EnsureAdmin()
    {
        if (!User.IsAdmin())
            throw new AppProblem("Only the admin can do this.", 403);
    }

    [HttpGet("stats")]
    public async Task<DashboardStats> Stats()
    {
        EnsureAdmin();
        return await _admin.GetStatsAsync();
    }

    [HttpGet("users")]
    public async Task<List<UserView>> Users()
    {
        EnsureAdmin();
        return await _admin.GetUsersAsync();
    }

    [HttpPost("officers")]
    public async Task<UserView> CreateOfficer(CreateOfficerRequest request, [FromServices] AccountService accounts)
    {
        EnsureAdmin();
        return await accounts.CreateOfficerAsync(request);
    }

    [HttpPost("users/{id:int}/role")]
    public async Task<UserView> ChangeRole(int id, UpdateUserRoleRequest request)
    {
        EnsureAdmin();
        return await _admin.ChangeUserRoleAsync(id, request);
    }

    [HttpPost("users/{id:int}/automated")]
    public async Task<UserView> MarkAutomated(int id)
    {
        EnsureAdmin();
        return await _admin.MarkAutomatedAsync(id);
    }

    [HttpPost("users/{id:int}/grants")]
    public async Task<DepositView> Grant(int id, AutomatedGrantRequest request, [FromServices] WalletService wallet)
    {
        EnsureAdmin();
        return await wallet.GrantAutomatedFundsAsync(User.GetUserId(), id, request);
    }

    [HttpPost("stocks")]
    public async Task<StockView> CreateStock(CreateStockRequest request)
    {
        EnsureAdmin();
        return await _admin.CreateStockAsync(request);
    }

    [HttpGet("simulated-expansion/status")]
    public async Task<FictionalExpansionStatus> SimulatedExpansionStatus()
    {
        EnsureAdmin();
        return await _expansion.GetStatusAsync();
    }

    [HttpPost("simulated-expansion/stop")]
    public async Task<ExpansionDrainResult> StopSimulatedExpansion()
    {
        EnsureAdmin();
        return await _expansion.StopAndDrainAsync();
    }

    [HttpGet("orders")]
    public async Task<List<OrderView>> AllOrders()
    {
        EnsureAdmin();
        return await _admin.GetAllOrdersAsync();
    }

    [HttpGet("trades")]
    public async Task<List<TradeView>> AllTrades()
    {
        EnsureAdmin();
        return await _admin.GetAllTradesAsync();
    }

    [HttpGet("currency")]
    public async Task<object> Currency()
    {
        EnsureAdmin();
        return new { code = await _admin.GetCurrencyAsync(), symbol = await _admin.GetCurrencySymbolAsync() };
    }

    [HttpPut("currency")]
    public async Task<object> SetCurrency([FromBody] SetCurrencyRequest request)
    {
        EnsureAdmin();
        await _admin.SetCurrencyAsync(request.Code, request.Symbol);
        return new { code = await _admin.GetCurrencyAsync(), symbol = await _admin.GetCurrencySymbolAsync() };
    }

    public record SetCurrencyRequest(string Code, string Symbol);
}
