namespace CodeBac.Application.Interfaces;

public interface IEmailSender
{
    Task SendEmailConfirmationAsync(string toEmail, string fullName, string confirmationLink, CancellationToken ct = default);
    Task SendPasswordResetAsync(string toEmail, string fullName, string resetLink, CancellationToken ct = default);
}
