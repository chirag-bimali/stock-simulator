using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StockExchange.Application.Contracts;
using StockExchange.Application.Services;

namespace StockExchange.Api.Controllers;

/// <summary>Market data anyone can see: stocks, charts, order book and news.</summary>
[ApiController]
[Route("api/market")]
[AllowAnonymous]
public class MarketController : ControllerBase
{
    private readonly MarketService _market;
    private readonly TradingService _trading;

    public MarketController(MarketService market, TradingService trading)
    {
        _market = market;
        _trading = trading;
    }

    [HttpGet("stocks")]
    public async Task<List<StockQuoteView>> Stocks() => await _market.GetStocksAsync();

    [HttpGet("stocks/{id:int}")]
    public async Task<StockView> Stock(int id) => await _market.GetStockAsync(id);

    [HttpGet("stocks/{id:int}/history")]
    public async Task<List<PricePointView>> History(int id) => await _market.GetPriceHistoryAsync(id);

    /// <summary>Candlestick candles for the price chart: 30-second candles by default.</summary>
    [HttpGet("stocks/{id:int}/candles")]
    public async Task<List<CandleView>> Candles(int id, [FromQuery] int seconds = 30, [FromQuery] int count = 60, [FromQuery] bool deep = false)
        => await _market.GetCandlesAsync(id, seconds, count, deep);

    /// <summary>A bounded, exclusive UTC range of candles from executed trades only.</summary>
    [HttpGet("stocks/{id:int}/candle-history")]
    public async Task<CandleHistoryView> CandleHistory(int id, [FromQuery] DateTimeOffset before,
        [FromQuery] int seconds = 60, [FromQuery] int count = 72)
        => await _market.GetCandleHistoryAsync(id, seconds, count, before);

    [HttpGet("stocks/{id:int}/orderbook")]
    public async Task<OrderBookView> OrderBook(int id) => await _market.GetOrderBookAsync(id);

    [HttpGet("stocks/{id:int}/trades")]
    public async Task<List<TradeView>> RecentTrades(int id) => await _trading.GetRecentTradesAsync(id);

    [HttpGet("trades")]
    public async Task<List<TradeView>> AllRecentTrades() => await _trading.GetRecentTradesAsync();

    [HttpGet("news")]
    public async Task<List<NewsView>> News() => await _market.GetNewsAsync();

    /// <summary>Public settings the frontend needs, currently the market currency.</summary>
    [HttpGet("settings")]
    public async Task<object> Settings() => new
    {
        code = await _market.GetSettingAsync("Currency", "NPR"),
        symbol = await _market.GetSettingAsync("CurrencySymbol", "Rs.")
    };
}
