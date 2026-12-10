using Microsoft.Extensions.Options;
using MimeKit;
using MimeKit.Text;

namespace Enhance.Api.Infrastructure.Email;

public sealed class FileEmailSender : IEmailSender
{
    private readonly EmailOptions _options;
    private readonly string _outbox;

    public FileEmailSender(IOptions<EmailOptions> options, IWebHostEnvironment env)
    {
        _options = options.Value;
        _outbox = Path.GetFullPath(Path.Combine(env.ContentRootPath, _options.OutboxPath));
        Directory.CreateDirectory(_outbox);
    }

    public string Provider => "File";

    public async Task SendAsync(EmailMessage message, CancellationToken ct = default)
    {
        var mime = new MimeMessage();
        mime.From.Add(new MailboxAddress(_options.FromName, _options.FromAddress));
        mime.To.Add(new MailboxAddress(message.ToName ?? string.Empty, message.To));
        mime.Subject = message.Subject;
        if (!string.IsNullOrWhiteSpace(message.ReplyTo)) mime.ReplyTo.Add(MailboxAddress.Parse(message.ReplyTo));
        if (!string.IsNullOrWhiteSpace(message.UnsubscribeUrl))
        {
            mime.Headers.Add("List-Unsubscribe", $"<{message.UnsubscribeUrl}>");
        }
        // Gmail and Yahoo treat a bulk unsubscribe link as trustworthy only when it can be done in one click, which is
        // the header below. A campaign email without it is one of the reasons a first send lands in spam.
        if (_options.OneClickUnsubscribe && !string.IsNullOrWhiteSpace(message.UnsubscribeUrl))
            mime.Headers.Add("List-Unsubscribe-Post", "List-Unsubscribe=One-Click");
        foreach (var header in message.Headers ?? new Dictionary<string, string>())
            mime.Headers[header.Key] = header.Value;

        var body = new BodyBuilder
        {
            HtmlBody = message.Html,
            TextBody = message.Text ?? EmailTemplates.ToPlainText(message.Html)
        };
        mime.Body = body.ToMessageBody();

        // A short suffix, because two messages to the same address in the same second are two messages: without it the
        // second write silently replaced the first and the outbox looked as though one of them had never been sent.
        var safe = string.Concat(message.To.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        var path = Path.Combine(_outbox, $"{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..8]}-{safe}.eml");
        await mime.WriteToAsync(path, ct);
    }
}
