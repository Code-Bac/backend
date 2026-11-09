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
            "[EMAIL - DEV ONLY] Confirmation link for {FullName} <{Email}>: {Link}",
            fullName, toEmail, confirmationLink);
        return Task.CompletedTask;
    }

    public Task SendPasswordResetAsync(string toEmail, string fullName, string resetLink, CancellationToken ct = default)
    {
        _logger.LogInformation(
            "[EMAIL - DEV ONLY] Password reset link for {FullName} <{Email}>: {Link}",
            fullName, toEmail, resetLink);
        return Task.CompletedTask;
    }
}
