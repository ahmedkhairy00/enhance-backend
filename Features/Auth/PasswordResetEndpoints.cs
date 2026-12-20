using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Domain.Validation;
using Enhance.Api.Infrastructure;
using Enhance.Api.Infrastructure.Email;
using Enhance.Api.Infrastructure.Sms;
using Enhance.Api.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Enhance.Api.Features.Auth;

public sealed record PasswordResetRequestDto(string? Email, string? Language);
public sealed record PasswordCodeRequestDto(string? Token);
public sealed record PasswordResetRedeemDto(string? Token, string? Code, string? NewPassword);

/// <summary>Setting a password from a provisioning link: the token, and nothing else.</summary>
public sealed record SetPasswordDto(string? Token, string? NewPassword);

/// <summary>
/// Getting back in without an administrator. Three routes and one row, in that order:
///
/// 1. <c>POST /api/auth/password/request</c> takes an address and answers the same thing whether or not it has an
///    account, so it cannot be used to find out who works here. When it does, the person gets a mail with a link.
/// 2. <c>GET /api/auth/password/reset/{token}</c> is the page reading the link before it shows a form. It changes
///    nothing, so a mail scanner that opens every link in an inbox cannot spend somebody's reset.
/// 3. <c>POST /api/auth/password/reset</c> takes the token, the code when the account has a number, and the new
///    password. Only here is the link spent, and only when the password really changes.
///
/// The routes are tenant free, like sign-in: an email link cannot know which workspace it belongs to. The token's own
/// row names it, and the handler sets the workspace from that row before it reads anything else, so a token is only
/// ever good for the person and the workspace it was made for.
/// </summary>
public static class PasswordResetEndpoints
{
    public const int TokenMinutes = 30;
    public const int CodeMinutes = 8;
    public const int CodeMaxAttempts = 5;
    public const int CodeMaxSends = 5;
    public static readonly TimeSpan ResendCooldown = TimeSpan.FromSeconds(60);

    /// <summary>
    /// The shortest time a request is allowed to take. The real path writes a row and sends a mail; the empty path
    /// answers at once, and the difference is a clock an attacker can read. Both wait out the same floor instead.
    /// </summary>
    private static readonly TimeSpan AnswerFloor = TimeSpan.FromMilliseconds(250);

    public static IEndpointRouteBuilder MapPasswordResetEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/auth/password").WithTags("Auth");

        group.MapPost("/request", async (PasswordResetRequestDto request, PasswordResetService reset,
            CancellationToken ct) =>
        {
            var started = Stopwatch.GetTimestamp();
            await reset.RequestAsync(request.Email, request.Language, ct);

            var elapsed = Stopwatch.GetElapsedTime(started);
            if (elapsed < AnswerFloor) await Task.Delay(AnswerFloor - elapsed, ct);

            // One answer for an account, for an address nobody owns, and for a workspace that is switched off.
            return Results.Ok(new { sent = true });
        })
        .WithName("PasswordResetRequest")
        .AllowAnonymous()
        .RequireRateLimiting("password");

        group.MapGet("/reset/{token}", async (string token, PasswordResetService reset, CancellationToken ct) =>
        {
            var preview = await reset.PreviewAsync(token, ct);
            if (preview is null) return InvalidLink();
            return Results.Ok(new
            {
                preview.Email,
                preview.PhoneHint,
                preview.RequiresCode,
                preview.ExpiresAt
            });
        })
        .WithName("PasswordResetPreview")
        .AllowAnonymous();

        group.MapPost("/code", async (PasswordCodeRequestDto request, PasswordResetService reset,
            CancellationToken ct) =>
        {
            var result = await reset.SendCodeAsync(request.Token, ct);
            switch (result.Status)
            {
                case CodeSendStatus.Invalid:
                    return InvalidLink();
                case CodeSendStatus.NoPhone:
                    return Problem("This account has no mobile number on file, so the email link alone completes the reset.",
                        StatusCodes.Status400BadRequest, "no_phone");
                case CodeSendStatus.TooSoon:
                    return Problem($"Wait {result.RetryInSeconds} seconds before asking for another code.",
                        StatusCodes.Status429TooManyRequests, "too_soon",
                        new() { ["retryInSeconds"] = result.RetryInSeconds });
                case CodeSendStatus.TooMany:
                    return Problem("This link has sent as many codes as it can. Ask for a new reset link.",
                        StatusCodes.Status429TooManyRequests, "too_many_codes");
                case CodeSendStatus.SendFailed:
                    return Problem("The code could not be sent. Try again, or open the link again for a new code.",
                        StatusCodes.Status503ServiceUnavailable, "send_failed");
                default:
                    return Results.Ok(new
                    {
                        sent = true,
                        result.PhoneHint,
                        expiresInSeconds = CodeMinutes * 60,
                        resendInSeconds = (int)ResendCooldown.TotalSeconds
                    });
            }
        })
        .WithName("PasswordResetCode")
        .AllowAnonymous()
        .RequireRateLimiting("passwordCode");

        // The link the operator's provisioning sends lands here. It is the same row and the same rules as a reset, with
        // one difference that is the whole reason it exists: there is no code on it, so a person setting a password for
        // the first time is not asked for a second factor they have never had. A row that carries a code is refused
        // here, which is what keeps the ordinary reset two-step.
        group.MapPost("/set", async (SetPasswordDto request, AppDbContext db, UserManager<AppUser> users,
            CancellationToken ct) =>
        {
            var raw = (request.Token ?? string.Empty).Trim();
            var password = request.NewPassword ?? string.Empty;
            if (raw.Length == 0) return ApiResults.BadRequest("token is required.");
            if (password.Length < 8) return ApiResults.BadRequest("password must be at least 8 characters.");

            var hash = OneTimeSecret.Hash(raw);
            var now = DateTimeOffset.UtcNow;
            var row = await db.PasswordResetTokens.FirstOrDefaultAsync(t =>
                t.TokenHash == hash && t.CodeHash == null && t.UsedAt == null && t.SupersededAt == null && t.ExpiresAt > now, ct);
            // The same refusal the redeem route gives, in the same shape: a sentence for the log and a stable code for
            // the screen, so a client that says this in Arabic says it from the code rather than from the English
            // sentence. An expired link and one that never existed are one condition here - the lookup cannot tell
            // them apart, and telling the caller which would tell a stranger whether a token was ever issued.
            if (row is null) return ApiResults.Coded(StatusCodes.Status400BadRequest, "Bad request",
                "That link is not valid, or it has expired. Ask for a new one.", "reset_link_invalid");

            var user = await db.Users.IgnoreQueryFilters().FirstOrDefaultAsync(u => u.Id == row.UserId, ct);
            if (user is null) return ApiResults.Coded(StatusCodes.Status400BadRequest, "Bad request",
                "That link is not valid, or it has expired. Ask for a new one.", "reset_link_invalid");
            if (!user.IsActive) return ApiResults.Forbidden("This account is switched off.");

            foreach (var validator in users.PasswordValidators)
            {
                var checkedResult = await validator.ValidateAsync(users, user, password);
                if (!checkedResult.Succeeded)
                    return ApiResults.BadRequest(string.Join(" ", checkedResult.Errors.Select(e => e.Description)));
            }

            // The password is written first and the link spent after it, so a failure leaves the link usable.
            user.PasswordHash = users.PasswordHasher.HashPassword(user, password);
            row.UsedAt = now;

            var others = await db.PasswordResetTokens
                .Where(t => t.UserId == user.Id && t.Id != row.Id && t.UsedAt == null && t.SupersededAt == null)
                .ToListAsync(ct);
            foreach (var other in others) other.SupersededAt = now;

            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        })
        .WithName("SetPassword")
        .AllowAnonymous();

        group.MapPost("/reset", async (PasswordResetRedeemDto request, PasswordResetService reset, CancellationToken ct) =>
        {
            var result = await reset.RedeemAsync(request.Token, request.Code, request.NewPassword, ct);
            switch (result.Status)
            {
                case RedeemStatus.Invalid:
                    return InvalidLink();
                case RedeemStatus.FieldErrors:
                    return result.Errors!.Problem();
                case RedeemStatus.CodeRequired:
                    return new FieldErrors().Custom("code", true, "Enter the six digit code we sent to your phone.").Problem();
                case RedeemStatus.CodeWrong:
                    return Problem("That code is not right.", StatusCodes.Status400BadRequest, "code_wrong",
                        new() { ["attemptsLeft"] = result.AttemptsLeft });
                case RedeemStatus.CodeExpired:
                    return Problem("That code has expired. Send a new one.", StatusCodes.Status400BadRequest, "code_expired");
                case RedeemStatus.CodeLocked:
                    return Problem("Too many wrong codes. Send a new one.", StatusCodes.Status400BadRequest, "code_locked");
                default:
                    return Results.NoContent();
            }
        })
        .WithName("PasswordResetRedeem")
        .AllowAnonymous()
        .RequireRateLimiting("passwordCode");

        return app;
    }

    /// <summary>
    /// One sentence, one code, for every way a link can be past its time: expired, already spent, replaced by a newer
    /// request, or made for somebody else. Saying which would tell a stranger something about the account.
    /// </summary>
    private static IResult InvalidLink() =>
        Problem("This reset link is no longer valid. Ask for a new one.", StatusCodes.Status400BadRequest, "reset_link_invalid");

    private static IResult Problem(string detail, int status, string code, Dictionary<string, object?>? extra = null)
    {
        var extensions = new Dictionary<string, object?> { ["code"] = code };
        foreach (var pair in extra ?? new()) extensions[pair.Key] = pair.Value;
        return Results.Problem(title: status == 429 ? "Too many requests" : "Bad request", detail: detail,
            statusCode: status, extensions: extensions);
    }
}

/// <summary>
/// One-time values, and the only arithmetic that matters here: a link value and a six digit code are both generated
/// from the operating system's random source, and only their hashes are ever stored or compared.
/// </summary>
public static class OneTimeSecret
{
    /// <summary>32 random bytes, written so they survive a URL unchanged.</summary>
    public static string NewToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>A six digit code, leading zeros kept: "004213" is a code like any other.</summary>
    public static string NewCode() => RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");

    /// <summary>Upper-case SHA-256 hex, which is what the row holds instead of the value.</summary>
    public static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    public static bool Matches(string value, string? hash)
    {
        if (string.IsNullOrWhiteSpace(hash)) return false;
        var actual = Encoding.UTF8.GetBytes(Hash(value));
        var expected = Encoding.UTF8.GetBytes(hash);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }
}

/// <summary>
/// The words in the mail, in the five languages the site runs. A person who asked for the link from an Arabic page
/// gets an Arabic mail, and one who asked from a page in a language this list does not know gets English.
/// </summary>
public sealed record PasswordResetWords(string Subject, string Heading, string Lead, string Button, string Ignore,
    string Fallback, string Preheader, bool IsRtl);

public static class PasswordResetText
{
    private static readonly Dictionary<string, PasswordResetWords> All = new(StringComparer.OrdinalIgnoreCase)
    {
        ["en"] = new(
            "Reset your {brand} password",
            "Reset your password",
            "Use the button below to choose a new password. The link works once and stops working after 30 minutes.",
            "Choose a new password",
            "If you did not ask for this, ignore this email. Your password stays as it is.",
            "If the button does not work, copy this address into your browser:",
            "A link to choose a new password, valid for 30 minutes.",
            false),
        ["ar"] = new(
            "إعادة تعيين كلمة المرور في {brand}",
            "إعادة تعيين كلمة المرور",
            "استخدم الزر أدناه لاختيار كلمة مرور جديدة. الرابط يعمل مرة واحدة ويتوقف بعد 30 دقيقة.",
            "اختيار كلمة مرور جديدة",
            "إذا لم تطلب هذا، تجاهل هذه الرسالة. كلمة المرور تبقى كما هي.",
            "إذا لم يعمل الزر، انسخ هذا العنوان إلى المتصفح:",
            "رابط لاختيار كلمة مرور جديدة، صالح لمدة 30 دقيقة.",
            true),
        ["es"] = new(
            "Restablece tu contraseña de {brand}",
            "Restablece tu contraseña",
            "Usa el botón de abajo para elegir una contraseña nueva. El enlace funciona una sola vez y deja de servir a los 30 minutos.",
            "Elegir una contraseña nueva",
            "Si no lo pediste, ignora este correo. Tu contraseña sigue igual.",
            "Si el botón no funciona, copia esta dirección en el navegador:",
            "Un enlace para elegir una contraseña nueva, válido 30 minutos.",
            false),
        ["de"] = new(
            "Passwort für {brand} zurücksetzen",
            "Passwort zurücksetzen",
            "Wählen Sie über die Schaltfläche unten ein neues Passwort. Der Link gilt einmal und läuft nach 30 Minuten ab.",
            "Neues Passwort wählen",
            "Wenn Sie das nicht angefordert haben, ignorieren Sie diese E-Mail. Ihr Passwort bleibt unverändert.",
            "Wenn die Schaltfläche nicht funktioniert, öffnen Sie diese Adresse im Browser:",
            "Ein Link zum Wählen eines neuen Passworts, 30 Minuten gültig.",
            false),
        ["fr"] = new(
            "Réinitialisez votre mot de passe {brand}",
            "Réinitialiser votre mot de passe",
            "Utilisez le bouton ci-dessous pour choisir un nouveau mot de passe. Le lien ne sert qu'une fois et expire au bout de 30 minutes.",
            "Choisir un nouveau mot de passe",
            "Si vous n'êtes pas à l'origine de cette demande, ignorez cet e-mail. Votre mot de passe reste inchangé.",
            "Si le bouton ne fonctionne pas, ouvrez cette adresse dans votre navigateur :",
            "Un lien pour choisir un nouveau mot de passe, valable 30 minutes.",
            false)
    };

    public static PasswordResetWords For(string? language) =>
        language is not null && All.TryGetValue(language, out var words) ? words : All["en"];
}

public sealed record PasswordResetPreview(string Email, string? PhoneHint, bool RequiresCode, DateTimeOffset ExpiresAt);

public enum CodeSendStatus { Sent, Invalid, NoPhone, TooSoon, TooMany, SendFailed }

public sealed record CodeSendResult(CodeSendStatus Status, string? PhoneHint = null, int RetryInSeconds = 0);

public enum RedeemStatus { Changed, Invalid, FieldErrors, CodeRequired, CodeWrong, CodeExpired, CodeLocked }

public sealed record RedeemResult(RedeemStatus Status, FieldErrors? Errors = null, int AttemptsLeft = 0);

/// <summary>
/// The whole of the reset, in one place so the three routes and the tests read the same rules.
/// </summary>
public sealed class PasswordResetService
{
    private readonly AppDbContext _db;
    private readonly UserManager<AppUser> _users;
    private readonly IEmailSender _email;
    private readonly ISmsSender _sms;
    private readonly EmailOptions _emailOptions;
    private readonly ITenantContext _tenant;
    private readonly ILookupNormalizer _lookup;
    private readonly ILogger<PasswordResetService> _log;

    public PasswordResetService(AppDbContext db, UserManager<AppUser> users, IEmailSender email, ISmsSender sms,
        IOptions<EmailOptions> emailOptions, ITenantContext tenant, ILookupNormalizer lookup,
        ILogger<PasswordResetService> log)
    {
        _db = db;
        _users = users;
        _email = email;
        _sms = sms;
        _emailOptions = emailOptions.Value;
        _tenant = tenant;
        _lookup = lookup;
        _log = log;
    }

    /// <summary>
    /// Sends the link, or does nothing at all. Nothing here returns a different answer for an address without an
    /// account, and every failure inside it (a switched off workspace, a mail provider that refuses) is logged and
    /// swallowed: the caller learns the same thing in every case.
    /// </summary>
    public async Task RequestAsync(string? email, string? language, CancellationToken ct)
    {
        var address = email?.Trim() ?? string.Empty;
        if (address.Length == 0 || address.Length > RuleSet.EmailMax) return;

        var user = await FindAccountAsync(address, ct);
        if (user is null) return;

        var workspace = await WorkspaceAsync(user.TenantId, ct);
        if (workspace is null) return;

        // From here on the request is inside the person's workspace, and every row it writes or reads is scoped to it.
        _tenant.Set(workspace);

        var now = DateTimeOffset.UtcNow;
        // One live link per person: an older one is marked replaced, which is refused exactly like a used one.
        await _db.PasswordResetTokens
            .Where(t => t.UserId == user.Id && t.UsedAt == null && t.SupersededAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(t => t.SupersededAt, now), ct);

        var raw = OneTimeSecret.NewToken();
        var row = new PasswordResetToken
        {
            TenantId = workspace.Id,
            UserId = user.Id,
            TokenHash = OneTimeSecret.Hash(raw),
            CreatedAt = now,
            ExpiresAt = now.AddMinutes(PasswordResetEndpoints.TokenMinutes),
            Language = await ResolveLanguageAsync(language, ct)
        };
        _db.PasswordResetTokens.Add(row);
        await _db.SaveChangesAsync(ct);

        var link = $"{_emailOptions.PublicWebUrl.TrimEnd('/')}/reset-password"
                   + $"?token={Uri.EscapeDataString(raw)}&ws={Uri.EscapeDataString(workspace.Slug)}";
        var words = PasswordResetText.For(row.Language);

        var body = new StringBuilder();
        body.Append(words.IsRtl ? "<div dir=\"rtl\" style=\"text-align:right\">" : "<div>");
        body.Append($"<p style=\"margin:0 0 18px\">{WebUtility.HtmlEncode(words.Lead)}</p>");
        body.Append($"<p style=\"margin:0 0 24px\"><a href=\"{WebUtility.HtmlEncode(link)}\" "
                    + $"style=\"display:inline-block;background:{EmailTemplates.Gold};color:{EmailTemplates.Ink};"
                    + "padding:14px 26px;text-decoration:none;letter-spacing:1px;text-transform:uppercase;font-size:13px\">"
                    + $"{WebUtility.HtmlEncode(words.Button)}</a></p>");
        body.Append($"<p style=\"margin:0 0 6px;font-size:13px;color:{EmailTemplates.Muted}\">{WebUtility.HtmlEncode(words.Fallback)}</p>");
        body.Append("<p style=\"margin:0 0 18px;font-size:13px;color:" + EmailTemplates.Muted
                    + ";word-break:break-all\">" + WebUtility.HtmlEncode(link) + "</p>");
        body.Append($"<p style=\"margin:0;font-size:13px;color:{EmailTemplates.Muted}\">{WebUtility.HtmlEncode(words.Ignore)}</p>");
        body.Append("</div>");

        var html = EmailTemplates.Wrap(workspace.Name, words.Heading, body.ToString(), null, null, words.Preheader);
        var plain = string.Join(Environment.NewLine,
            words.Heading, string.Empty, words.Lead, string.Empty, link, string.Empty, words.Ignore);

        try
        {
            await _email.SendAsync(new EmailMessage(
                user.Email ?? address, user.FullName,
                words.Subject.Replace("{brand}", workspace.Name), html, plain), ct);
            _log.LogInformation("A password reset link was sent to account {UserId} in workspace {Workspace}.",
                user.Id, workspace.Slug);
        }
        catch (Exception ex)
        {
            // The provider's own words are already in the exception; the caller still gets the same answer.
            _log.LogError(ex, "The password reset mail for account {UserId} was not sent.", user.Id);
        }
    }

    /// <summary>
    /// What the page needs before it shows a form: which account the link is for, whether a code is coming, and when
    /// the link stops working. Read only.
    /// </summary>
    public async Task<PasswordResetPreview?> PreviewAsync(string? token, CancellationToken ct)
    {
        var row = await LiveRowAsync(token, tracking: false, ct);
        if (row is null) return null;

        var user = await UserAsync(row.UserId, ct);
        var workspace = user is null ? null : await WorkspaceAsync(user.TenantId, ct);
        if (user is null || workspace is null) return null;

        _tenant.Set(workspace);
        return new PasswordResetPreview(user.Email ?? string.Empty, PhoneNumbers.Mask(user.PhoneNumber),
            RequiresCode(user), row.ExpiresAt);
    }

    /// <summary>
    /// Sends a six digit code to the number on the account. The first code goes out when the page opens, and a person
    /// whose code never arrived can ask again after a minute; both go through here, so both are held to the same
    /// cooldown and the same ceiling on how many codes one link may send.
    /// </summary>
    public async Task<CodeSendResult> SendCodeAsync(string? token, CancellationToken ct)
    {
        var row = await LiveRowAsync(token, tracking: true, ct);
        if (row is null) return new CodeSendResult(CodeSendStatus.Invalid);

        var user = await UserAsync(row.UserId, ct);
        var workspace = user is null ? null : await WorkspaceAsync(user.TenantId, ct);
        if (user is null || workspace is null) return new CodeSendResult(CodeSendStatus.Invalid);

        _tenant.Set(workspace);

        if (!_sms.IsConfigured)
        {
            _log.LogInformation("SMS is not configured on this deployment, so the reset for account {UserId} stays on the email link.", user.Id);
            return new CodeSendResult(CodeSendStatus.NoPhone);
        }

        var phone = PhoneNumbers.Normalize(user.PhoneNumber);
        if (phone is null) return new CodeSendResult(CodeSendStatus.NoPhone);

        var now = DateTimeOffset.UtcNow;
        if (row.CodeSentAt is { } last)
        {
            var wait = PasswordResetEndpoints.ResendCooldown - (now - last);
            if (wait > TimeSpan.Zero)
                return new CodeSendResult(CodeSendStatus.TooSoon, PhoneNumbers.Mask(phone), (int)Math.Ceiling(wait.TotalSeconds));
        }

        if (row.CodeSends >= PasswordResetEndpoints.CodeMaxSends)
            return new CodeSendResult(CodeSendStatus.TooMany, PhoneNumbers.Mask(phone));

        var code = OneTimeSecret.NewCode();
        row.CodeHash = OneTimeSecret.Hash(code);
        row.CodeExpiresAt = now.AddMinutes(PasswordResetEndpoints.CodeMinutes);
        row.CodeSentAt = now;
        row.CodeSends++;
        row.CodeAttempts = 0;
        row.Phone = phone;
        await _db.SaveChangesAsync(ct);

        try
        {
            await _sms.SendAsync(new SmsMessage(phone, SmsText(workspace.Name, code)), ct);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "The password reset code for account {UserId} was not sent.", user.Id);
            return new CodeSendResult(CodeSendStatus.SendFailed, PhoneNumbers.Mask(phone));
        }

        _log.LogInformation("A password reset code was sent to account {UserId} in workspace {Workspace}.", user.Id, workspace.Slug);
        return new CodeSendResult(CodeSendStatus.Sent, PhoneNumbers.Mask(phone));
    }

    /// <summary>
    /// The one place a password changes. The code is checked first when the account has a number, the new password
    /// against the same validators the rest of the application uses, and the row is spent last, so a request that
    /// fails anywhere leaves the link exactly as it was.
    /// </summary>
    public async Task<RedeemResult> RedeemAsync(string? token, string? code, string? newPassword, CancellationToken ct)
    {
        var row = await LiveRowAsync(token, tracking: true, ct);
        if (row is null) return new RedeemResult(RedeemStatus.Invalid);

        var user = await UserAsync(row.UserId, ct);
        var workspace = user is null ? null : await WorkspaceAsync(user.TenantId, ct);
        if (user is null || workspace is null) return new RedeemResult(RedeemStatus.Invalid);

        _tenant.Set(workspace);

        if (RequiresCode(user))
        {
            var now = DateTimeOffset.UtcNow;
            if (string.IsNullOrWhiteSpace(code)) return new RedeemResult(RedeemStatus.CodeRequired);
            if (row.CodeHash is null || row.CodeExpiresAt is null || row.CodeExpiresAt <= now)
                return new RedeemResult(RedeemStatus.CodeExpired);
            if (row.CodeAttempts >= PasswordResetEndpoints.CodeMaxAttempts)
                return new RedeemResult(RedeemStatus.CodeLocked);

            if (!OneTimeSecret.Matches(code.Trim(), row.CodeHash))
            {
                row.CodeAttempts++;
                await _db.SaveChangesAsync(ct);
                var left = Math.Max(0, PasswordResetEndpoints.CodeMaxAttempts - row.CodeAttempts);
                return new RedeemResult(RedeemStatus.CodeWrong, AttemptsLeft: left);
            }
        }

        var errors = new FieldErrors();
        if (string.IsNullOrWhiteSpace(newPassword))
        {
            errors.Required("newPassword", newPassword);
        }
        else if (newPassword.Length < RuleSet.PasswordMin || newPassword.Length > RuleSet.PasswordMax)
        {
            errors.Length("newPassword", newPassword, RuleSet.PasswordMin, RuleSet.PasswordMax);
        }
        else
        {
            // The same validators a change from inside the app runs, so a password accepted here is accepted there.
            foreach (var validator in _users.PasswordValidators)
            {
                var check = await validator.ValidateAsync(_users, user, newPassword);
                if (check.Succeeded) continue;
                foreach (var failure in check.Errors) errors.Custom("newPassword", true, failure.Description);
                break;
            }
        }

        if (errors.Any) return new RedeemResult(RedeemStatus.FieldErrors, errors);

        // Stored the way every other password in the application is: the same hasher, one write, and no window where
        // the account has no password at all.
        user.PasswordHash = _users.PasswordHasher.HashPassword(user, newPassword!);
        var updated = await _users.UpdateAsync(user);
        if (!updated.Succeeded)
        {
            _log.LogError("The password for account {UserId} was not written: {Errors}", user.Id,
                string.Join(" ", updated.Errors.Select(e => e.Description)));
            return new RedeemResult(RedeemStatus.Invalid);
        }

        row.UsedAt = DateTimeOffset.UtcNow;
        row.CodeHash = null;
        row.CodeExpiresAt = null;
        row.CodeAttempts = 0;
        await _db.SaveChangesAsync(ct);

        _log.LogInformation("Account {UserId} in workspace {Workspace} set a new password from an emailed link.",
            user.Id, workspace.Slug);
        return new RedeemResult(RedeemStatus.Changed);
    }

    /// <summary>
    /// The six digit message. One GSM-7 segment: the code first, the product named, the expiry stated, and no link,
    /// because a link in an SMS is what trains people to click links in SMS.
    /// </summary>
    public static string SmsText(string brand, string code)
    {
        var name = brand.Length > 20 ? brand[..20].TrimEnd() : brand;
        return $"{name}: {code} is your password reset code. It expires in {PasswordResetEndpoints.CodeMinutes} minutes. "
               + "If this was not you, ignore this message.";
    }

    private bool RequiresCode(AppUser user) =>
        _sms.IsConfigured && PhoneNumbers.Normalize(user.PhoneNumber) is not null;

    /// <summary>
    /// The live row for a token, or null. Expired, spent and replaced all answer the same way here, so every caller
    /// that gets a row knows it is good to use.
    /// </summary>
    private async Task<PasswordResetToken?> LiveRowAsync(string? token, bool tracking, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 200) return null;
        var hash = OneTimeSecret.Hash(token);
        var now = DateTimeOffset.UtcNow;
        var query = tracking ? _db.PasswordResetTokens : _db.PasswordResetTokens.AsNoTracking();
        return await query.FirstOrDefaultAsync(
            t => t.TokenHash == hash && t.UsedAt == null && t.SupersededAt == null && t.ExpiresAt > now, ct);
    }

    /// <summary>
    /// The account an address belongs to, across every workspace. The account table is one table for the platform,
    /// and an address is unique across it, so this is the same lookup sign-in makes.
    /// </summary>
    private async Task<AppUser?> FindAccountAsync(string address, CancellationToken ct)
    {
        var normalized = _lookup.NormalizeEmail(address) ?? address.ToUpperInvariant();
        var user = await _db.Users.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(u => u.DeletedAt == null && (u.NormalizedEmail == normalized || u.NormalizedUserName == normalized), ct);
        if (user is not null && !user.IsActive) return null;
        return user;
    }

    private Task<AppUser?> UserAsync(Guid id, CancellationToken ct) =>
        _db.Users.IgnoreQueryFilters().FirstOrDefaultAsync(u => u.Id == id && u.DeletedAt == null, ct);

    /// <summary>A workspace a person can still sign in to. A removed or switched off one is not.</summary>
    private Task<Tenant?> WorkspaceAsync(Guid id, CancellationToken ct) =>
        _db.Tenants.AsNoTracking().FirstOrDefaultAsync(
            t => t.Id == id && t.DeletedAt == null && t.IsActive, ct);

    /// <summary>
    /// The language to write the mail in: what the page asked for when this site runs it, otherwise the workspace's
    /// own default. A code the list does not know is answered with English rather than with nothing.
    /// </summary>
    private async Task<string> ResolveLanguageAsync(string? language, CancellationToken ct)
    {
        var active = await _db.Languages.AsNoTracking().Where(l => l.IsActive).ToListAsync(ct);
        if (!string.IsNullOrWhiteSpace(language))
        {
            var asked = active.FirstOrDefault(l => string.Equals(l.Code, language.Trim(), StringComparison.OrdinalIgnoreCase));
            if (asked is not null) return asked.Code;
        }
        return (active.FirstOrDefault(l => l.IsDefault) ?? active.FirstOrDefault())?.Code ?? "en";
    }
}
