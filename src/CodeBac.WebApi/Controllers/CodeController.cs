using CodeBac.Application.Common;
using CodeBac.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace CodeBac.WebApi.Controllers;

[ApiController]
[Route("api/v1/code")]
[EnableRateLimiting("code-run")] // 10 runs/min per student (spec BE-08)
public class CodeController : ControllerBase
{
    private readonly ICodeRunner _codeRunner;

    public CodeController(ICodeRunner codeRunner)
    {
        _codeRunner = codeRunner;
    }

    [HttpGet("languages")]
    public ActionResult<List<string>> GetSupportedLanguages()
    {
        return Ok(new List<string> { "python" });
    }

    [HttpPost("run")]
    [Authorize]
    public async Task<ActionResult<RunResult>> RunCode([FromBody] RunRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Code))
        {
            throw new AppException("Code cannot be empty.", "INVALID_CODE", 400);
        }

        if (!string.Equals(request.Language, "python", StringComparison.OrdinalIgnoreCase))
        {
            throw new AppException($"Language '{request.Language}' is not supported. Supported languages: python.", "UNSUPPORTED_LANGUAGE", 400);
        }

        // Clamp sandbox timeout to 5.0 seconds
        var sanitizedRequest = request with { TimeoutSeconds = Math.Clamp(request.TimeoutSeconds, 1, 5) };

        var result = await _codeRunner.ExecuteAsync(sanitizedRequest, ct);
        return Ok(result);
    }
}

