namespace Enhance.Api.Infrastructure;

public sealed class JwtOptions
{
    public string Issuer { get; set; } = "https://enhance-api.local";
    public string Audience { get; set; } = "enhance-web";
    public string Key { get; set; } = "change-this-signing-key-in-production-32chars-min";
    public int ExpiryMinutes { get; set; } = 480;
}

public sealed class StorageOptions
{
    public string Provider { get; set; } = "Local";

    /// <summary>
    /// Which media store the pipeline writes to: Local (development, the host's disk) or ImageKit (QA and production).
    /// Separate from Provider on purpose, so the media move can ship with uploads still local and be switched on its
    /// own, after the existing files are copied and verified.
    /// </summary>
    public string MediaStore { get; set; } = "Local";
    public string LocalRoot { get; set; } = "storage";
    public string PublicBaseUrl { get; set; } = "http://localhost:5080";
    public S3Options S3 { get; set; } = new();
}

public sealed class ImageKitOptions
{
    /// <summary>The account's URL endpoint, for example https://ik.imagekit.io/lhzdndsnw. Every stored path is served
    /// from it.</summary>
    public string UrlEndpoint { get; set; } = string.Empty;

    /// <summary>The public key. Only needed for uploads from a browser; the server path uses the private key alone.</summary>
    public string PublicKey { get; set; } = string.Empty;

    /// <summary>The private key, a deployment secret. Never in the repository.</summary>
    public string PrivateKey { get; set; } = string.Empty;

    /// <summary>
    /// Removes what a host panel puts around a pasted value: the newline that came with the copy, and the quotes the
    /// panel showed it in. Only the edges are touched - a key's own characters are never altered. A stray newline
    /// inside the private key produces a 401 that reads exactly like a wrong key, which is a false trail worth
    /// closing here rather than in the log.
    /// </summary>
    public void TrimPasted()
    {
        PrivateKey = TrimPasted(PrivateKey);
        PublicKey = TrimPasted(PublicKey);
        UrlEndpoint = TrimPasted(UrlEndpoint);
    }

    private static string TrimPasted(string value) => value.Trim().Trim('"').Trim();
}

public sealed class S3Options
{
    public string Bucket { get; set; } = string.Empty;
    public string Region { get; set; } = "auto";
    public string? ServiceUrl { get; set; }
    public string AccessKey { get; set; } = string.Empty;
    public string SecretKey { get; set; } = string.Empty;
    public bool ForcePathStyle { get; set; } = true;
    public string PublicBaseUrl { get; set; } = string.Empty;
}

public sealed class MediaOptions
{
    public string FFmpegPath { get; set; } = "ffmpeg";
    public string FFprobePath { get; set; } = "ffprobe";
    public long MaxUploadBytes { get; set; } = 209_715_200;
    public int[] ImageWidths { get; set; } = { 400, 800, 1200, 1600, 2400 };
    public int WebpQuality { get; set; } = 82;
    public int ChunkSizeBytes { get; set; } = 10 * 1024 * 1024;
    public string UploadTempPath { get; set; } = "App_Data/uploads";

    /// <summary>Transcode keeps the 720p rendition and poster FFmpeg makes; Passthrough stores the file as uploaded.</summary>
    public string VideoMode { get; set; } = "Transcode";

    /// <summary>Media bytes one workspace may keep, originals and renditions together. 0 means no limit.</summary>
    public long WorkspaceQuotaBytes { get; set; }
}

public sealed class EmailOptions
{
    public string Provider { get; set; } = "File";
    public string OutboxPath { get; set; } = "outbox";
    public string FromName { get; set; } = "Enhance";
    public string FromAddress { get; set; } = "no-reply@enhance.local";
    public string PublicWebUrl { get; set; } = "http://localhost:4200";
    public string PublicApiUrl { get; set; } = "http://localhost:5080";

    /// <summary>Where a reply goes. Empty means the From address, which is a mailbox nobody reads.</summary>
    public string ReplyTo { get; set; } = string.Empty;

    /// <summary>
    /// The header Gmail and Yahoo look for before they trust a bulk unsubscribe link. On unless a sender's provider
    /// handles it itself.
    /// </summary>
    public bool OneClickUnsubscribe { get; set; } = true;

    /// <summary>
    /// Messages per minute the worker is allowed to hand a sender. Zero means no limit, which is right for the file
    /// outbox and wrong for a real provider: a sudden thousand is what gets an account throttled or blocked.
    /// </summary>
    public int MaxPerMinute { get; set; }

    /// <summary>The key a provider's bounce and complaint callbacks must carry. Empty turns the callback off.</summary>
    public string EventsKey { get; set; } = string.Empty;

    public SmtpOptions Smtp { get; set; } = new();
    public ApiSenderOptions Api { get; set; } = new();
}

/// <summary>
/// A provider's HTTPS send API: an endpoint, a key, and the From address that provider has verified. Left blank by
/// default, because an unconfigured workspace must never be able to reach the network by accident.
/// </summary>
public sealed class ApiSenderOptions
{
    public string Endpoint { get; set; } = string.Empty;
    public string ApiKey { get; set; } = string.Empty;
    public string ProviderName { get; set; } = string.Empty;
    public string FromAddress { get; set; } = string.Empty;
}

public sealed class SmtpOptions
{
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 587;
    public bool UseStartTls { get; set; } = true;
    public string UserName { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
}

/// <summary>
/// The SMS side of a password reset: the code that goes to the number on the account.
///
/// <see cref="Provider"/> is the whole switch. "None", the default, means the deployment has no gateway, and a reset
/// then completes on the email link alone: the route logs that and carries on rather than failing the reset, because
/// a second factor nobody configured must not become a wall in front of the only door. "File" writes the message to
/// a folder, which is what the test suite uses so no test ever needs the network. "TextBee" is the real one.
/// </summary>
public sealed class SmsOptions
{
    public string Provider { get; set; } = "None";
    public string OutboxPath { get; set; } = "outbox/sms";
    public TextBeeOptions TextBee { get; set; } = new();
}

/// <summary>
/// TextBee, the open-source Android gateway: one HTTPS call per message, authenticated with the account's API key,
/// and the message leaves from the SIM of the phone registered to that account.
/// </summary>
public sealed class TextBeeOptions
{
    public string Endpoint { get; set; } = "https://api.textbee.dev/api/v1/gateway/send-sms";
    public string ApiKey { get; set; } = string.Empty;

    /// <summary>The phone to send from when the account has several. Empty means the account's default device.</summary>
    public string DeviceId { get; set; } = string.Empty;
}
