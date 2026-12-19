using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StockExchange.Api;
using StockExchange.Application;
using StockExchange.Application.Contracts;
using StockExchange.Application.Services;

namespace StockExchange.Api.Controllers;

/// <summary>
/// The officer's area: review IPO applications from companies (verify or reject),
/// let verified IPOs open early, see who applied, and run the allotment.
/// </summary>
[ApiController]
[Route("api/officer")]
[Authorize]
public class OfficerController : ControllerBase
{
    private readonly IpoService _ipos;

    public OfficerController(IpoService ipos)
    {
        _ipos = ipos;
    }

    private void EnsureOfficer()
    {
        if (!User.CanManageIpos())
            throw new AppProblem("Only the exchange officer or admin can do this.", 403);
    }

    /// <summary>Every IPO application and IPO, for the officer's review desk.</summary>
    [HttpGet("ipos")]
    public async Task<List<IpoView>> Ipos()
    {
        EnsureOfficer();
        return await _ipos.GetAllIposAsync();
    }

    /// <summary>Verifies an application with the final details and opening date (or re-schedules an upcoming IPO).</summary>
    [HttpPost("ipos/{id:int}/approve")]
    public async Task<IpoView> Approve(int id, ReviewIpoRequest request)
    {
        EnsureOfficer();
        return await _ipos.ApproveAsync(id, request);
    }

    /// <summary>Rejects a submitted application with a written reason.</summary>
    [HttpPost("ipos/{id:int}/reject")]
    public async Task<IpoView> Reject(int id, RejectIpoRequest request)
    {
        EnsureOfficer();
        return await _ipos.RejectAsync(id, request);
    }

    /// <summary>Opens a verified IPO before its scheduled date.</summary>
    [HttpPost("ipos/{id:int}/release")]
    public async Task<IpoView> Release(int id)
    {
        EnsureOfficer();
        return await _ipos.ReleaseAsync(id);
    }

    [HttpPost("ipos/{id:int}/allot")]
    public async Task<AllotResultView> Allot(int id)
    {
        EnsureOfficer();
        return await _ipos.AllotAsync(id);
    }

    [HttpPost("ipos/{id:int}/close")]
    public async Task<IActionResult> Close(int id)
    {
        EnsureOfficer();
        await _ipos.CloseAsync(id);
        return NoContent();
    }

    /// <summary>Who applied for an IPO, so the officer can confirm the list.</summary>
    [HttpGet("ipos/{id:int}/applications")]
    public async Task<List<IpoApplicantRowView>> Applications(int id)
    {
        EnsureOfficer();
        return await _ipos.GetApplicantsAsync(id);
    }
}
