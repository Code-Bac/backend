using System.Text;
using CodeBac.Application.Common;
using CodeBac.Application.Interfaces;
using CodeBac.Application.Options;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace CodeBac.WebApi.Controllers;

[ApiController]
[Route("api/v1/code")]
public class CodeController : ControllerBase
{
    private const int MaxCodeBytes = 64 * 1024;
    private const int MaxStdinBytes = 16 * 1024;

    private readonly ICodeRunner _codeRunner;
    private readonly IOptionsMonitor<RunnerOptions> _runnerOptions;

    public CodeController(ICodeRunner codeRunner, IOptionsMonitor<RunnerOptions> runnerOptions)
    {
        _codeRunner = codeRunner;
        _runnerOptions = runnerOptions;
    }

    [HttpGet("languages")]
    public ActionResult<IReadOnlyList<string>> GetSupportedLanguages()
    {
        return Ok(_runnerOptions.CurrentValue.GetNormalizedLanguages());
    }

    [HttpPost("run")]
    [Authorize(Roles = "student,admin")]
    [EnableRateLimiting("code-run")] // 10 runs/min per user (spec BE-08)
    public async Task<ActionResult<RunResult>> RunCode([FromBody] RunRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Code))
        {
            throw new AppException("Code cannot be empty.", ErrorCodes.InvalidCode, 400);
        }

        if (Encoding.UTF8.GetByteCount(request.Code) > MaxCodeBytes)
        {
            throw new AppException("Code cannot exceed 64 KB.", ErrorCodes.InvalidCode, 400);
        }

        if (!string.IsNullOrEmpty(request.Stdin) && Encoding.UTF8.GetByteCount(request.Stdin) > MaxStdinBytes)
        {
            throw new AppException("Stdin cannot exceed 16 KB.", ErrorCodes.ValidationError, 400);
        }

        var supportedLanguages = _runnerOptions.CurrentValue.GetNormalizedLanguages();
        var normalizedLanguage = request.Language?.Trim() ?? string.Empty;
        if (!supportedLanguages.Contains(normalizedLanguage, StringComparer.OrdinalIgnoreCase))
        {
            throw new AppException(
                $"Language '{request.Language}' is not supported. Supported languages: {string.Join(", ", supportedLanguages)}.",
                ErrorCodes.UnsupportedLanguage,
                400);
        }

        // Clamp sandbox timeout to 5.0 seconds and normalize language casing
        var sanitizedRequest = request with
        {
            Language = normalizedLanguage.ToLowerInvariant(),
            TimeoutSeconds = Math.Clamp(request.TimeoutSeconds, 1, 5)
        };

        var result = await _codeRunner.ExecuteAsync(sanitizedRequest, ct);
        return Ok(result);
    }
}
