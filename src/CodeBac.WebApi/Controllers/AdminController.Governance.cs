using System.Text.Json;
using CodeBac.Application.Common;
using CodeBac.Application.DTOs.Review;
using CodeBac.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CodeBac.WebApi.Controllers;

public partial class AdminController
{
    // GET /api/v1/admin/audit-log?page=1&pageSize=20&action=&userId=
    [HttpGet("audit-log")]
    [Authorize(Roles = "admin")]
    public async Task<ActionResult<PagedResult<AuditLogDto>>> GetAuditLog(
        [FromQuery] int page = PagedResult.DefaultPage,
        [FromQuery] int pageSize = PagedResult.DefaultPageSize,
        [FromQuery] string? action = null,
        [FromQuery] Guid? userId = null,
        CancellationToken ct = default)
    {
        PagedResult.Validate(page, pageSize);

        var query = _db.AuditLogs.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(action))
        {
            var normalizedAction = action.Trim().ToUpperInvariant();
            query = query.Where(a => a.Action.ToUpper() == normalizedAction);
        }

        if (userId.HasValue)
        {
            query = query.Where(a => a.UserId == userId.Value);
        }

        var rowPage = await query
            .OrderByDescending(a => a.CreatedAt)
            .ThenByDescending(a => a.Id)
            .Select(a => new AuditLogRow(
                a.Id,
                a.UserId,
                a.User != null ? a.User.Email : null,
                a.Action,
                a.Details,
                a.CreatedAt))
            .ToPagedResultAsync(page, pageSize, ct);

        var items = rowPage.Items
            .Select(r => new AuditLogDto(
                r.Id,
                r.UserId,
                r.UserEmail,
                r.Action,
                r.Details,
                TryExtractCorrelationId(r.Details),
                r.CreatedAt))
            .ToList();

        return Ok(new PagedResult<AuditLogDto>
        {
            Items = items,
            TotalCount = rowPage.TotalCount,
            Page = rowPage.Page,
            PageSize = rowPage.PageSize
        });
    }

    private sealed record AuditLogRow(
        Guid Id,
        Guid? UserId,
        string? UserEmail,
        string Action,
        string? Details,
        DateTime CreatedAt);

    private static string? TryExtractCorrelationId(string? details)
    {
        if (string.IsNullOrWhiteSpace(details))
        {
            return null;
        }

        var trimmed = details.TrimStart();
        if (!trimmed.StartsWith('{'))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("correlationId", out var prop) &&
                prop.ValueKind == JsonValueKind.String)
            {
                return prop.GetString();
            }
        }
        catch (JsonException)
        {
            // Legacy non-JSON details rows simply omit a structured correlation id.
        }

        return null;
    }
}

