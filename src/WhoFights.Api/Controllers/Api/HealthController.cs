using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using WhoFights.Web;

namespace WhoFights.Api.Controllers.Api;

[ApiController]
[Route("api/health")]
public class HealthController(IWebHostEnvironment env) : ControllerBase
{
    private const string Version = "v1";

    [HttpGet]
    public IActionResult Get() => Ok(new
    {
        status = "ok",
        environment = env.EnvironmentName,
        version = Version,
        serverTimeUtc = DateTimeOffset.UtcNow,
    });

    /// <summary>
    /// Echoes the identity carried by the caller's <c>Authorization: Bearer</c> token - a diagnostic for
    /// confirming this API is actually validating tokens minted by WhoFights.Auth, not just that it starts.
    /// </summary>
    [HttpGet("whoami")]
    [Authorize]
    public IActionResult WhoAmI() => Ok(new { id = User.GetUserId(), email = User.GetUserEmail() });
}
