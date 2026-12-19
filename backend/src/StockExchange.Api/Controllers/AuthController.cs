using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StockExchange.Api;
using StockExchange.Application.Contracts;
using StockExchange.Application.Services;

namespace StockExchange.Api.Controllers;

[ApiController]
[Route("api/auth")]
public class AuthController : ControllerBase
{
    private readonly AccountService _accounts;

    public AuthController(AccountService accounts)
    {
        _accounts = accounts;
    }

    [HttpPost("register")]
    [AllowAnonymous]
    public async Task<LoginResult> Register(RegisterRequest request) =>
        await _accounts.RegisterAsync(request);

    [HttpPost("login")]
    [AllowAnonymous]
    public async Task<LoginResult> Login(LoginRequest request) =>
        await _accounts.LoginAsync(request);

    [HttpGet("me")]
    [Authorize]
    public async Task<UserView> Me() =>
        await _accounts.GetUserAsync(User.GetUserId());
}
