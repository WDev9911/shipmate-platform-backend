using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.RateLimiting;
using ShipMate.API.Middlewares;
using ShipMate.Application.DTOs.ProductDefinitions;
using ShipMate.Application.Interfaces.Services;

namespace ShipMate.API.Controllers;

[ApiController]
[Route("api/workspaces/{workspaceId:guid}/product-definition")]
[Authorize]
public class ProductDefinitionController : ControllerBase
{
    private readonly IProductDefinitionService _productDefinitionService;
    private readonly IProductDefinitionAnalysisService _productDefinitionAnalysisService;
    private readonly ICurrentUserService _currentUserService;

    public ProductDefinitionController(
        IProductDefinitionService productDefinitionService,
        IProductDefinitionAnalysisService productDefinitionAnalysisService,
        ICurrentUserService currentUserService)
    {
        _productDefinitionService = productDefinitionService;
        _productDefinitionAnalysisService = productDefinitionAnalysisService;
        _currentUserService = currentUserService;
    }

    [HttpGet]
    public async Task<IActionResult> Get(Guid workspaceId)
    {
        var result = await _productDefinitionService.GetAsync(_currentUserService.UserId!.Value, workspaceId);
        return Ok(result);
    }

    [HttpPost("analyze")]
    [EnableRateLimiting(AiRateLimits.Ai)]
    public async Task<IActionResult> Analyze(
        Guid workspaceId,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] AnalyzeProductDefinitionRequest? request,
        CancellationToken cancellationToken)
    {
        var result = await _productDefinitionAnalysisService.AnalyzeAsync(
            _currentUserService.UserId!.Value, workspaceId, request, cancellationToken);
        return Ok(result);
    }

    [HttpPost("questions")]
    [EnableRateLimiting(AiRateLimits.Ai)]
    public async Task<IActionResult> AskQuestions(
        Guid workspaceId,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] AnalyzeProductDefinitionRequest? request,
        CancellationToken cancellationToken)
    {
        var result = await _productDefinitionAnalysisService.AskQuestionsAsync(
            _currentUserService.UserId!.Value, workspaceId, request, cancellationToken);
        return Ok(result);
    }

    [HttpPut("constraints")]
    public async Task<IActionResult> UpdateConstraints(Guid workspaceId, UpdateProjectConstraintsRequest request)
    {
        var result = await _productDefinitionService.UpdateConstraintsAsync(
            _currentUserService.UserId!.Value, workspaceId, request);
        return Ok(result);
    }

    [HttpGet("report")]
    public async Task<IActionResult> GetReport(Guid workspaceId)
    {
        var result = await _productDefinitionService.GetReportAsync(_currentUserService.UserId!.Value, workspaceId);
        return Ok(result);
    }

    [HttpPost("ready")]
    public async Task<IActionResult> MarkReadyForLock(Guid workspaceId)
    {
        var result = await _productDefinitionService.MarkReadyForLockAsync(_currentUserService.UserId!.Value, workspaceId);
        return Ok(result);
    }

    [HttpPost("committed-features")]
    public async Task<IActionResult> AddCommittedFeature(Guid workspaceId, CreateCommittedFeatureRequest request)
    {
        var result = await _productDefinitionService.AddCommittedFeatureAsync(
            _currentUserService.UserId!.Value, workspaceId, request);
        return StatusCode(StatusCodes.Status201Created, result);
    }

    [HttpPatch("committed-features/{featureId:guid}")]
    public async Task<IActionResult> UpdateCommittedFeature(
        Guid workspaceId, Guid featureId, UpdateCommittedFeatureRequest request)
    {
        var result = await _productDefinitionService.UpdateCommittedFeatureAsync(
            _currentUserService.UserId!.Value, workspaceId, featureId, request);
        return Ok(result);
    }

    [HttpDelete("committed-features/{featureId:guid}")]
    public async Task<IActionResult> DeleteCommittedFeature(Guid workspaceId, Guid featureId)
    {
        await _productDefinitionService.DeleteCommittedFeatureAsync(
            _currentUserService.UserId!.Value, workspaceId, featureId);
        return NoContent();
    }
}
