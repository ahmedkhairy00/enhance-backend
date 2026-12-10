using System.Net.Http.Json;
using Microsoft.Extensions.Options;

namespace Enhance.Api.Infrastructure.Sms;

/// <summary>One short message: a number in international format, and the words.</summary>
public sealed record SmsMessage(string To, string Text);

/// <summary>
/// One way to send an SMS, behind one interface, exactly as <see cref="Email.IEmailSender"/> does for mail: a real
/// gateway, a file outbox for development and the test suite, and a sender that is not configured.
/// </summary>
public interface ISmsSender
{
    string Provider { get; }

    /// <summary>
    /// Whether this deployment can send at all. The reset flow asks before it offers a code step: an unconfigured
    /// gateway falls back to the email link alone instead of promising a code that would never arrive.
    /// </summary>
    bool IsConfigured { get; }

    Task SendAsync(SmsMessage message, CancellationToken ct = default);
}

/// <summary>
/// TextBee: an Android phone the account owns is the gateway, and one HTTPS call hands it a message. A 200 means
/// textbee accepted it, not that the handset received it; delivery is reported later, on their side.
/// </summary>
public sealed class TextBeeSmsSender : ISmsSender
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    private readonly TextBeeOptions _options;

    public TextBeeSmsSender(IOptions<SmsOptions> options) => _options = options.Value.TextBee;

    public string Provider => "TextBee";

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_options.ApiKey);

    public async Task SendAsync(SmsMessage message, CancellationToken ct = default)
    {
        if (!IsConfigured) throw new InvalidOperationException("Sms:TextBee:ApiKey is not configured.");

        var body = new Dictionary<string, object?>
        {
            // Recipients are an array in textbee's API, one number per entry, in international format.
            ["recipients"] = new[] { message.To },
            ["message"] = message.Text
        };
        if (!string.IsNullOrWhiteSpace(_options.DeviceId)) body["deviceId"] = _options.DeviceId;

        using var request = new HttpRequestMessage(HttpMethod.Post, _options.Endpoint)
        {
            Content = JsonContent.Create(body)
        };
        request.Headers.Add("x-api-key", _options.ApiKey);

        using var response = await Http.SendAsync(request, ct);
        if (response.IsSuccessStatusCode) return;

        // The provider's own words, kept short. Textbee answers 400 until the account's email is verified and 429
        // when a plan's daily or monthly allowance is spent, and those two sentences are the whole diagnosis.
        var detail = await response.Content.ReadAsStringAsync(ct);
        if (detail.Length > 300) detail = detail[..300];
        throw new HttpRequestException($"The SMS gateway refused the message ({(int)response.StatusCode}): {detail}");
    }
}

/// <summary>
/// The development and test sender: the message is written to a folder instead of being handed to a carrier, so a
/// suite that exercises the code step never reaches the network and a developer can read the code back.
/// </summary>
public sealed class FileSmsSender : ISmsSender
{
    private readonly string _outbox;

    public FileSmsSender(IOptions<SmsOptions> options, IWebHostEnvironment env)
    {
        _outbox = Path.GetFullPath(Path.Combine(env.ContentRootPath, options.Value.OutboxPath));
        Directory.CreateDirectory(_outbox);
    }

    public string Provider => "File";

    public bool IsConfigured => true;

    public async Task SendAsync(SmsMessage message, CancellationToken ct = default)
    {
        var safe = string.Concat(message.To.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        var path = Path.Combine(_outbox, $"{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..8]}-{safe}.txt");
        await File.WriteAllTextAsync(path, $"To: {message.To}{Environment.NewLine}{message.Text}{Environment.NewLine}", ct);
    }
}

/// <summary>
/// No gateway configured. It never pretends to send: <see cref="IsConfigured"/> is false, so the reset flow skips the
/// code step entirely and says why in the log.
/// </summary>
public sealed class NoSmsSender : ISmsSender
{
    public string Provider => "None";
    public bool IsConfigured => false;

    public Task SendAsync(SmsMessage message, CancellationToken ct = default) =>
        throw new InvalidOperationException("No SMS sender is configured; Sms:Provider is None.");
}
