using Microsoft.AspNetCore.Mvc;

namespace CodeBac.WebApi.Controllers;

[ApiController]
[Route("api/v1/health")]
public class HealthController : ControllerBase
{
    [HttpGet]
    [HttpGet("/health")]
    public IActionResult Check()
    {
        return Ok(new
        {
            status = "healthy",
            service = "CodeBac Backend API",
            timestamp = DateTime.UtcNow.AddHours(2)
        });
    }
}