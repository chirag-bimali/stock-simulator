using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StockExchange.Api;
using StockExchange.Application.Contracts;
using StockExchange.Application.Services;

namespace StockExchange.Api.Controllers;

/// <summary>The investor's own area: portfolio, orders, trades, wallet, watchlist, IPOs.</summary>
[ApiController]
[Route("api/investor")]
[Authorize]
public class InvestorController : ControllerBase
{
    private readonly PortfolioService _portfolio;
    private readonly TradingService _trading;
    private readonly WalletService _wallet;
    private readonly MarketService _market;
    private readonly IpoService _ipos;
    private readonly AdminService _admin;
    private readonly EsewaService _esewa;

    public InvestorController(PortfolioService portfolio, TradingService trading, WalletService wallet,
        MarketService market, IpoService ipos, AdminService admin, EsewaService esewa)
    {
        _portfolio = portfolio;
        _trading = trading;
        _wallet = wallet;
        _market = market;
        _ipos = ipos;
        _admin = admin;
        _esewa = esewa;
    }

    // ---- Portfolio ----
    [HttpGet("portfolio")]
    public async Task<PortfolioView> Portfolio() => await _portfolio.GetPortfolioAsync(User.GetUserId());

    [HttpGet("equity-curve")]
    public async Task<List<EquityPointView>> EquityCurve() => await _portfolio.GetEquityCurveAsync(User.GetUserId());

    [HttpGet("leaderboard")]
    public async Task<List<PortfolioService.LeaderboardRow>> Leaderboard() => await _portfolio.GetLeaderboardAsync();

    [HttpGet("currency")]
    public async Task<object> Currency() => new { code = await _admin.GetCurrencyAsync(), symbol = await _admin.GetCurrencySymbolAsync() };

    // ---- Orders and trades ----
    [HttpPost("orders")]
    public async Task<PlaceOrderResult> PlaceOrder(PlaceOrderRequest request) =>
        await _trading.PlaceOrderAsync(User.GetUserId(), request);

    [HttpGet("orders")]
    public async Task<List<OrderView>> MyOrders() => await _trading.GetMyOrdersAsync(User.GetUserId());

    [HttpGet("orders/open")]
    public async Task<List<OrderView>> MyOpenOrders() => await _trading.GetMyOrdersAsync(User.GetUserId(), openOnly: true);

    [HttpPost("orders/{id:int}/cancel")]
    public async Task<OrderView> CancelOrder(int id) => await _trading.CancelOrderAsync(User.GetUserId(), id);

    [HttpGet("trades")]
    public async Task<List<InvestorTradeView>> MyTrades() => await _trading.GetMyTradesAsync(User.GetUserId());

    // ---- Wallet and deposits ----
    [HttpGet("wallet")]
    public async Task<WalletView> Wallet() => await _wallet.GetWalletAsync(User.GetUserId());

    [HttpPost("wallet/deposit")]
    public async Task<DepositView> Deposit(DepositRequest request) =>
        await _wallet.DepositAsync(User.GetUserId(), request);

    /// <summary>
    /// Starts an eSewa ePay v2 payment: returns the eSewa address and the signed form fields.
    /// The browser posts those fields to eSewa, which sends the shopper back to the callback.
    /// </summary>
    [HttpPost("wallet/esewa/initiate")]
    public EsewaPaymentForm StartEsewa(EsewaInitiateRequest request) =>
        _esewa.BuildPaymentForm(User.GetUserId(), StockExchange.Application.Input.PositiveAmount(request.Amount, "Amount"));

    [HttpGet("ledger")]
    public async Task<List<LedgerEntryView>> Ledger() => await _wallet.GetLedgerAsync(User.GetUserId());

    // ---- Watchlist ----
    [HttpGet("watchlist")]
    public async Task<List<WatchlistItemView>> Watchlist() => await _market.GetWatchlistAsync(User.GetUserId());

    [HttpPost("watchlist/{stockId:int}")]
    public async Task<IActionResult> AddToWatchlist(int stockId)
    {
        await _market.AddToWatchlistAsync(User.GetUserId(), stockId);
        return NoContent();
    }

    [HttpDelete("watchlist/{stockId:int}")]
    public async Task<IActionResult> RemoveFromWatchlist(int stockId)
    {
        await _market.RemoveFromWatchlistAsync(User.GetUserId(), stockId);
        return NoContent();
    }

    // ---- IPOs ----
    [HttpGet("ipos")]
    public async Task<List<IpoView>> Ipos() => await _ipos.GetPublicIposAsync(User.GetUserId());

    [HttpGet("ipos/{id:int}")]
    public async Task<IpoView> Ipo(int id) => await _ipos.GetIpoAsync(id, User.GetUserId());

    [HttpPost("ipos/apply")]
    public async Task<IpoView> Apply(ApplyIpoRequest request) =>
        await _ipos.ApplyAsync(User.GetUserId(), request);
}
