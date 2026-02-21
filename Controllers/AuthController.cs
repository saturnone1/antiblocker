using Microsoft.AspNetCore.Mvc;
using antiblocker.Services;

namespace antiblocker.Controllers;

[ApiController]
[Route("api/[controller]")]
public class AuthController : ControllerBase
{
    private readonly AuthService _authService;

    public AuthController(AuthService authService)
    {
        _authService = authService;
    }

    [HttpPost("login")]
    public IActionResult Login([FromBody] LoginRequest request)
    {
        if (!_authService.ValidatePassword(request.Password))
            return Unauthorized("Invalid password");

        var token = _authService.CreateSession();
        return Ok(new { token });
    }
}

public class LoginRequest
{
    public string Password { get; set; } = "";
}
