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

        var body = new BodyBuilder
        {
            HtmlBody = message.Html,
            TextBody = message.Text ?? StripHtml(message.Html)
        };
        mime.Body = body.ToMessageBody();

        var safe = string.Concat(message.To.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        var path = Path.Combine(_outbox, $"{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}-{safe}.eml");
        await mime.WriteToAsync(path, ct);
    }

    private static string StripHtml(string html)
    {
        var text = System.Text.RegularExpressions.Regex.Replace(html, "<[^>]+>", " ");
        return System.Text.RegularExpressions.Regex.Replace(text, "\\s+", " ").Trim();
    }
}
