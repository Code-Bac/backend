using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Progress;
using CodeBac.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CodeBac.WebApi.Controllers;

[ApiController]
[Route("api/v1/progress")]
[Authorize(Roles = "student")]
public class ProgressController : ControllerBase
{
    private readonly IWeakTopicService _weakTopics;
    private readonly ICurrentUserService _currentUser;

    public ProgressController(IWeakTopicService weakTopics, ICurrentUserService currentUser)
    {
        _weakTopics = weakTopics;
        _currentUser = currentUser;
    }

    // GET /api/v1/progress/weak-topics
    [HttpGet("weak-topics")]
    public async Task<ActionResult<IReadOnlyList<WeakTopicDto>>> GetWeakTopics(CancellationToken ct)
    {
        var studentId = _currentUser.UserId;
        if (studentId == Guid.Empty)
        {
            throw new ForbiddenException("Invalid student identity.");
        }

        return Ok(await _weakTopics.GetWeakTopicsAsync(studentId, ct));
    }
}
