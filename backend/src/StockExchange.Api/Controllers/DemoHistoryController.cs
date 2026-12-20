using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Npgsql;
using StockExchange.Application.Contracts;
using StockExchange.Infrastructure;

namespace StockExchange.Api.Controllers;

[ApiController, AllowAnonymous, Route("api/market/stocks/{id:int}/demo-candles")]
public class DemoHistoryController(AppDbContext db) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<DemoHistoryPage>> Get(int id, int seconds = 60, int limit = 300,
        string? before = null, CancellationToken token = default)
    {
        if (seconds is not (60 or 300 or 900 or 1800 or 3600 or 14400 or 86400) || limit is < 1 or > 300)
            return BadRequest(new { message = "Choose a supported demo interval and a limit between 1 and 300." });
        DateTime? cursor = null;
        if (before != null)
        {
            string[] formats = ["yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'+00:00'"];
            if (!DateTime.TryParseExact(before, formats, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var utc))
                return BadRequest(new { message = "before must be an ISO timestamp in UTC." });
            cursor = utc;
        }
        try
        {
            var page = await db.ReadDemoHistoryAsync(id, seconds, limit, cursor, token);
            return page == null ? NotFound() : Ok(page);
        }
        catch (DemoHistoryPendingException) { return Unpublished(); }
        catch (PostgresException ex) when (ex.SqlState is "42P01" or "3F000") { return Unpublished(); }
    }

    private ObjectResult Unpublished() => StatusCode(503, new { message = "Demo history has not been published." });
}
