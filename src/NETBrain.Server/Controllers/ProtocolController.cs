using Microsoft.AspNetCore.Mvc;
using NETBrain.Core.Protocol;
using System.Text.Json;

namespace NETBrain.Server.Controllers;

[ApiController]
[Route("api/nbp")]
public class ProtocolController : ControllerBase
{
    private readonly ProtocolHandler _handler;
    public ProtocolController(ProtocolHandler handler) { _handler = handler; }

    [HttpPost]
    public async Task<IActionResult> Process([FromBody] JsonElement msg)
    {
        var response = await _handler.ProcessMessageAsync(msg.GetRawText());
        return Content(response, "application/json");
    }

    [HttpGet("health")]
    public IActionResult Health() => Ok(new { status = "healthy", service = "NETBrain", version = "1.0.0" });
}
