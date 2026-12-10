using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;
using MimeKit.Text;

namespace Enhance.Api.Infrastructure.Email;

public sealed class SmtpEmailSender : IEmailSender
{
    private readonly EmailOptions _options;

    public SmtpEmailSender(IOptions<EmailOptions> options) => _options = options.Value;

    public string Provider => "Smtp";

    public async Task SendAsync(EmailMessage message, CancellationToken ct = default)
    {
        var smtp = _options.Smtp;
        if (string.IsNullOrWhiteSpace(smtp.Host))
            throw new InvalidOperationException("Email:Smtp:Host is not configured.");

        var mime = new MimeMessage();
        mime.From.Add(new MailboxAddress(_options.FromName, _options.FromAddress));
        mime.To.Add(new MailboxAddress(message.ToName ?? string.Empty, message.To));
        mime.Subject = message.Subject;
        if (!string.IsNullOrWhiteSpace(message.ReplyTo)) mime.ReplyTo.Add(MailboxAddress.Parse(message.ReplyTo));
        if (!string.IsNullOrWhiteSpace(message.UnsubscribeUrl))
            mime.Headers.Add("List-Unsubscribe", $"<{message.UnsubscribeUrl}>");
        // Gmail and Yahoo treat a bulk unsubscribe link as trustworthy only when it can be done in one click, which is
        // the header below. A campaign email without it is one of the reasons a first send lands in spam.
        if (_options.OneClickUnsubscribe && !string.IsNullOrWhiteSpace(message.UnsubscribeUrl))
            mime.Headers.Add("List-Unsubscribe-Post", "List-Unsubscribe=One-Click");
        foreach (var header in message.Headers ?? new Dictionary<string, string>())
            mime.Headers[header.Key] = header.Value;

        mime.Body = new BodyBuilder
        {
            HtmlBody = message.Html,
            TextBody = message.Text
        }.ToMessageBody();

        using var client = new SmtpClient();
        var socketOptions = smtp.UseStartTls ? SecureSocketOptions.StartTls : SecureSocketOptions.Auto;
        await client.ConnectAsync(smtp.Host, smtp.Port, socketOptions, ct);
        if (!string.IsNullOrWhiteSpace(smtp.UserName))
            await client.AuthenticateAsync(smtp.UserName, smtp.Password, ct);
        await client.SendAsync(mime, ct, null);
        await client.DisconnectAsync(true, ct);
    }
}
