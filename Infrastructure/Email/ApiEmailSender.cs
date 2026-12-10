using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.Options;

namespace Enhance.Api.Infrastructure.Email;

/// <summary>
/// The sender for a real mail provider: one HTTPS call per message, to whatever endpoint the workspace is configured
/// with. It exists so a workspace can send from its own domain through a provider that holds the SPF and DKIM records,
/// which is the only way bulk mail stops landing in spam. Nothing is signed up for here; without an endpoint and a key
/// configured the app falls back to the file outbox and never reaches the network.
/// </summary>
public sealed class ApiEmailSender : IEmailSender
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    private readonly EmailOptions _options;

    public ApiEmailSender(IOptions<EmailOptions> options) => _options = options.Value;

    public string Provider => string.IsNullOrWhiteSpace(_options.Api.ProviderName) ? "Api" : _options.Api.ProviderName;

    public async Task SendAsync(EmailMessage message, CancellationToken ct = default)
    {
        var api = _options.Api;
        if (string.IsNullOrWhiteSpace(api.Endpoint))
            throw new InvalidOperationException("Email:Api:Endpoint is not configured.");

        var body = new Dictionary<string, object?>
        {
            ["from"] = string.IsNullOrWhiteSpace(api.FromAddress)
                ? $"{_options.FromName} <{_options.FromAddress}>"
                : $"{_options.FromName} <{api.FromAddress}>",
            ["to"] = new[] { string.IsNullOrWhiteSpace(message.ToName) ? message.To : $"{message.ToName} <{message.To}>" },
            ["subject"] = message.Subject,
            ["html"] = message.Html,
            ["text"] = message.Text,
            ["reply_to"] = string.IsNullOrWhiteSpace(message.ReplyTo) ? NullIfBlank(_options.ReplyTo) : message.ReplyTo,
            ["headers"] = message.Headers ?? new Dictionary<string, string>()
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, api.Endpoint)
        {
            Content = JsonContent.Create(body)
        };
        if (!string.IsNullOrWhiteSpace(api.ApiKey))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", api.ApiKey);

        using var response = await Http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            // The provider's own words, kept short: the recipient row shows this and the campaign counts the failure.
            var detail = await response.Content.ReadAsStringAsync(ct);
            if (detail.Length > 300) detail = detail[..300];
            throw new HttpRequestException($"The mail provider refused the message ({(int)response.StatusCode}): {detail}");
        }
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
