using CodeBac.Application.Interfaces;
using Microsoft.Extensions.Logging;

namespace CodeBac.Infrastructure.Services;

/// <summary>
/// Placeholder email sender — logs emails to console. 
/// Replace with SendGrid / SMTP in production.
/// </summary>
public class EmailSender : IEmailSender
{
    private readonly ILogger<EmailSender> _logger;

    public EmailSender(ILogger<EmailSender> logger)
    {
        _logger = logger;
    }

    public Task SendEmailConfirmationAsync(string toEmail, string fullName, string confirmationLink, CancellationToken ct = default)
    {
        _logger.LogInformation(
            "Email dispatch {Event} queued (dev placeholder; recipient and token redacted).",
            "email_confirmation_queued");
        return Task.CompletedTask;
    }

    public Task SendPasswordResetAsync(string toEmail, string fullName, string resetLink, CancellationToken ct = default)
    {
        _logger.LogInformation(
            "Email dispatch {Event} queued (dev placeholder; recipient and token redacted).",
            "password_reset_queued");
        return Task.CompletedTask;
    }
}
