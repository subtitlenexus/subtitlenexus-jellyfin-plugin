using System;
using System.Net.Mime;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.SubtitleNexus.Services;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.SubtitleNexus.Api;






[ApiController]
[Authorize(Policy = Policies.RequiresElevation)]
[Route("SubtitleNexus")]
[Produces(MediaTypeNames.Application.Json)]
public class SubtitleNexusController : ControllerBase
{
    private readonly SubtitleGenerator _generator;
    private readonly NexusApiClient _api;
    private readonly ILibraryManager _libraryManager;
    private readonly ILogger<SubtitleNexusController> _logger;

    
    
    
    
    
    
    
    public SubtitleNexusController(
        SubtitleGenerator generator,
        NexusApiClient api,
        ILibraryManager libraryManager,
        ILogger<SubtitleNexusController> logger)
    {
        _generator = generator;
        _api = api;
        _libraryManager = libraryManager;
        _logger = logger;
    }

    
    
    
    
    
    
    
    
    [HttpPost("Generate")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<object>> Generate(
        [FromQuery, BindRequired] Guid itemId,
        CancellationToken cancellationToken)
    {
        var config = Plugin.Instance?.Configuration
            ?? throw new InvalidOperationException("Plugin not initialized");

        var item = _libraryManager.GetItemById(itemId);
        if (item is null)
        {
            return NotFound(new { error = $"Item {itemId} not found" });
        }

        _logger.LogInformation("Generate requested for {Name} ({Id})", item.Name, itemId);

        try
        {
            var result = await _generator.ProcessItemAsync(item, config, cancellationToken).ConfigureAwait(false);
            return Ok(new
            {
                itemId = itemId.ToString(),
                name = item.Name,
                result = result.ToString(),
            });
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Subtitle generation failed for {Id}", itemId);
            return StatusCode(
                StatusCodes.Status500InternalServerError,
                new { error = ex.Message });
        }
    }

    
    
    
    
    
    
    [HttpPost("Validate")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<object>> Validate(CancellationToken cancellationToken)
    {
        var config = Plugin.Instance?.Configuration
            ?? throw new InvalidOperationException("Plugin not initialized");

        if (string.IsNullOrWhiteSpace(config.ApiKey))
        {
            return Ok(new { ok = false, error = "API key not set" });
        }

        _api.Configure(config.ApiKey, config.Domain);

        try
        {
            await _api.HealthAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return Ok(new { ok = false, error = $"Health check failed: {ex.Message}" });
        }

        try
        {
            var validate = await _api.ValidateKeyAsync(cancellationToken).ConfigureAwait(false);
            var user = await _api.UserInfoAsync(cancellationToken).ConfigureAwait(false);
            return Ok(new
            {
                ok = true,
                validate = validate?.ToString(),
                user = user?.ToString(),
            });
        }
        catch (Exception ex)
        {
            return Ok(new { ok = false, error = $"Key validation failed: {ex.Message}" });
        }
    }
}
