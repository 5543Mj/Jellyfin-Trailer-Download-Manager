using System.Text.Json.Nodes;
using Jellyfin.Plugin.TrailerManager.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.TrailerManager.Api;

/// <summary>Administrator-only API for the trailer downloader.</summary>
[ApiController]
[Authorize(Policy = "RequiresElevation")]
[Route("TrailerManager")]
public sealed class TrailerManagerController : ControllerBase
{
    private readonly TrailerManagerService _service;

    public TrailerManagerController(TrailerManagerService service) => _service = service;

    [HttpGet("Status")]
    public IActionResult Status()
    {
        try { return Ok(_service.GetStatus()); }
        catch (Exception ex) { return StatusCode(500, new { message = ex.Message }); }
    }

    [HttpGet("Settings")]
    public IActionResult Settings()
    {
        try { return Ok(_service.GetSettings()); }
        catch (Exception ex) { return BadRequest(new { message = ex.Message }); }
    }

    [HttpGet("Connection")]
    public IActionResult Connection()
    {
        try { return Ok(_service.GetConnectionSettings()); }
        catch (Exception ex) { return StatusCode(500, new { message = ex.Message }); }
    }

    [HttpPost("Connection")]
    public IActionResult SaveConnection([FromBody] JsonObject settings)
    {
        try { return Ok(_service.SaveConnectionSettings(settings)); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
        catch (Exception ex) { return BadRequest(new { message = ex.Message }); }
    }

    [HttpPost("Settings")]
    public IActionResult SaveSettings([FromBody] JsonObject settings)
    {
        try { _service.SaveSettings(settings); return Ok(_service.GetSettings()); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
        catch (Exception ex) { return BadRequest(new { message = ex.Message }); }
    }

    [HttpPost("Install")]
    public IActionResult Install()
    {
        try { _service.StartInstall(); return Accepted(_service.GetStatus()); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
        catch (Exception ex) { return BadRequest(new { message = ex.Message }); }
    }

    [HttpPost("Run")]
    public IActionResult Run()
    {
        try { _service.StartScan(); return Accepted(_service.GetStatus()); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
        catch (Exception ex) { return BadRequest(new { message = ex.Message }); }
    }
}
