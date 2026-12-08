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
    public string LocalRoot { get; set; } = "storage";
    public string PublicBaseUrl { get; set; } = "http://localhost:5080";
    public S3Options S3 { get; set; } = new();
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
    public SmtpOptions Smtp { get; set; } = new();
}

public sealed class SmtpOptions
{
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 587;
    public bool UseStartTls { get; set; } = true;
    public string UserName { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
}
