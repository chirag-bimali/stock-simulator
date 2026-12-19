using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StockExchange.Api;
using StockExchange.Application;
using StockExchange.Application.Contracts;
using StockExchange.Application.Services;

namespace StockExchange.Api.Controllers;

/// <summary>
/// The company representative's area: submit an IPO application, edit it while it is not verified yet,
/// and follow its status.
/// </summary>
[ApiController]
[Route("api/company")]
[Authorize]
public class CompanyController : ControllerBase
{
    private readonly IpoService _ipos;

    public CompanyController(IpoService ipos)
    {
        _ipos = ipos;
    }

    private void EnsureCompany()
    {
        if (!User.IsCompany())
            throw new AppProblem("Only company representatives can do this.", 403);
    }

    /// <summary>This company's own IPO applications, newest first.</summary>
    [HttpGet("applications")]
    public async Task<List<IpoView>> MyApplications()
    {
        EnsureCompany();
        return await _ipos.GetMyApplicationsAsync(User.GetUserId());
    }

    /// <summary>Submits a new IPO application; it waits for the officer's review.</summary>
    [HttpPost("applications")]
    public async Task<IpoView> Submit(SubmitIpoRequest request)
    {
        EnsureCompany();
        return await _ipos.SubmitAsync(User.GetUserId(), request);
    }

    /// <summary>Edits the company's own application while it is Submitted or Rejected (a rejected one goes back for review).</summary>
    [HttpPut("applications/{id:int}")]
    public async Task<IpoView> Update(int id, SubmitIpoRequest request)
    {
        EnsureCompany();
        return await _ipos.UpdateAsync(User.GetUserId(), id, request);
    }
}
