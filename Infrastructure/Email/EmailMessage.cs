namespace Enhance.Api.Infrastructure.Email;

public sealed record EmailMessage(
    string To,
    string? ToName,
    string Subject,
    string Html,
    string? Text = null,
    string? UnsubscribeUrl = null,
    string? ReplyTo = null);

public interface IEmailSender
{
    string Provider { get; }
    Task SendAsync(EmailMessage message, CancellationToken ct = default);
}
