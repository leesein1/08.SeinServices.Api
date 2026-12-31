using Microsoft.AspNetCore.Cors;
using Microsoft.AspNetCore.Mvc;

namespace SeinServices.Api.Controllers.MacroDeck;

[ApiController]
[Route("api/macro-deck")]
[EnableCors("MacroDeckWeb")]
public sealed class MacroDeckHealthController : ControllerBase
{
    [HttpGet("health")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public IActionResult Health() => Ok(new { service = "macro-deck-gateway", version = 1 });
}
