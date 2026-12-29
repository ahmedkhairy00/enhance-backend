using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Enhance.Api.Common;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Features.Admin;
using Enhance.Api.Features.Appointments;
using Enhance.Api.Features.Auth;
using Enhance.Api.Features.Setup;
using Enhance.Api.Features.Tenancy;
using Enhance.Api.Features.Content;
using Enhance.Api.Features.Email;
using Enhance.Api.Features.Leads;
using Enhance.Api.Features.Meta;
using Enhance.Api.Features.Match;
using Enhance.Api.Features.Media;
using Enhance.Api.Features.Ownership;
using Enhance.Api.Features.Properties;
using Enhance.Api.Features.Owner;
using Enhance.Api.Features.Ownership;
using Enhance.Api.Features.Projects;
using Enhance.Api.Features.Developers;
using Enhance.Api.Features.Permissions;
using Enhance.Api.Features.Platform;
using Enhance.Api.Features.Teams;
using Enhance.Api.Features.Reports;
using Enhance.Api.Features.Sales;
using Enhance.Api.Features.Viewings;
using Enhance.Api.Features.Contracts;
using Enhance.Api.Features.Billing;
using Enhance.Api.Features.Build;
using Enhance.Api.Infrastructure;
using Enhance.Api.Infrastructure.Email;
using Enhance.Api.Infrastructure.Media;
using Enhance.Api.Infrastructure.Storage;
using Enhance.Api.Infrastructure.Tenancy;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Enhance.Api.Infrastructure.Configuration;
using Microsoft.AspNetCore.DataProtection;
using System.Threading.RateLimiting;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Hangfire;
using Hangfire.InMemory;
using Hangfire.SqlServer;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

builder.Services.AddSingleton<Enhance.Api.Data.StartupState>();
builder.Services.AddScoped<TenantContext>();
builder.Services.AddScoped<ITenantContext>(sp => sp.GetRequiredService<TenantContext>());
// The other principal in the application: a person who owns a flat and works with several companies. Separate from
// the tenant on purpose, and empty on every request until an owner token fills it.
builder.Services.AddScoped<OwnerContext>();
builder.Services.AddScoped<IOwnerContext>(sp => sp.GetRequiredService<OwnerContext>());
builder.Services.AddScoped<TenantStore>();

builder.Services.AddDbContext<AppDbContext>((sp, options) =>
{
    var provider = config["Database:Provider"] ?? "Sqlite";
    var tenant = sp.GetRequiredService<ITenantContext>();

    if (provider.Equals("SqlServer", StringComparison.OrdinalIgnoreCase))
    {
        var connection = tenant.ConnectionString ?? config.GetConnectionString("SqlServer");
        options.UseSqlServer(connection, sql => sql.EnableRetryOnFailure());
    }
    else
    {
        var connection = tenant.ConnectionString ?? config.GetConnectionString("Sqlite") ?? "Data Source=App_Data/enhance.db";
        options.UseSqlite(connection);
    }

    // The model and the migration snapshot are allowed to disagree in this application: additive schema changes live
    // in SchemaPatches, which every start applies before anything reads a table, and a migration is generated for them
    // later. EF Core 9 treats that disagreement as a fatal error inside Migrate(), and because Migrate runs before the
    // API listens, that error answers every route with HTTP 500.30. The warning is expected here, so it is not fatal.
    options.ConfigureWarnings(w => w.Ignore(RelationalEventId.PendingModelChangesWarning));
});

// An owner is not an Identity user, so his password is hashed by the same algorithm through the same interface, on his
// own row. Registering it explicitly is what makes that a decision rather than an accident of DI.
builder.Services.AddScoped<IPasswordHasher<Enhance.Api.Domain.OwnerAccount>,
    PasswordHasher<Enhance.Api.Domain.OwnerAccount>>();

builder.Services.AddIdentityCore<AppUser>(o =>
{
    o.Password.RequiredLength = 8;
    o.Password.RequireDigit = true;
    o.Password.RequireNonAlphanumeric = false;
    o.Password.RequireUppercase = false;
    o.User.RequireUniqueEmail = true;
})
.AddRoles<IdentityRole<Guid>>()
.AddEntityFrameworkStores<AppDbContext>()
.AddSignInManager()
.AddDefaultTokenProviders();

builder.Services.Configure<JwtOptions>(config.GetSection("Jwt"));
// The market's own rules for the owner side: appointment length, the cap on companies per unit, the nudge window.
builder.Services.Configure<OwnershipOptions>(config.GetSection("Ownership"));
builder.Services.Configure<StorageOptions>(config.GetSection("Storage"));
builder.Services.Configure<MediaOptions>(config.GetSection("Media"));
builder.Services.Configure<EmailOptions>(config.GetSection("Email"));
builder.Services.Configure<SmsOptions>(config.GetSection("Sms"));
// The panel has been seen writing Email__Smtp__Port as Email_Smtp_Port. A flattened name is a different key at the
// root of the configuration, so section binding never sees it: the mail settings look set in the panel while the
// sender quietly runs on its defaults. Overlay the flattened spelling of every mail key, without touching a default.
builder.Services.PostConfigure<EmailOptions>(options =>
{
    options.Provider = Settings.ReadOverride(config, "Email:Provider") ?? options.Provider;
    options.OutboxPath = Settings.ReadOverride(config, "Email:OutboxPath") ?? options.OutboxPath;
    options.FromName = Settings.ReadOverride(config, "Email:FromName") ?? options.FromName;
    options.FromAddress = Settings.ReadOverride(config, "Email:FromAddress") ?? options.FromAddress;
    options.PublicWebUrl = Settings.ReadOverride(config, "Email:PublicWebUrl") ?? options.PublicWebUrl;
    options.PublicApiUrl = Settings.ReadOverride(config, "Email:PublicApiUrl") ?? options.PublicApiUrl;
    options.Smtp.Host = Settings.ReadOverride(config, "Email:Smtp:Host") ?? options.Smtp.Host;
    options.Smtp.Port = Settings.ReadOverrideInt(config, "Email:Smtp:Port") ?? options.Smtp.Port;
    options.Smtp.UseStartTls = Settings.ReadOverrideBool(config, "Email:Smtp:UseStartTls") ?? options.Smtp.UseStartTls;
    options.Smtp.UserName = Settings.ReadOverride(config, "Email:Smtp:UserName") ?? options.Smtp.UserName;
    options.Smtp.Password = Settings.ReadOverride(config, "Email:Smtp:Password") ?? options.Smtp.Password;
});

// The same flattened-spelling fallback the mail keys get, for the same reason: a key the panel wrote as
// Sms_TextBee_ApiKey is invisible to section binding, and the gateway would look configured while sending nothing.
builder.Services.PostConfigure<SmsOptions>(options =>
{
    options.Provider = Settings.ReadOverride(config, "Sms:Provider") ?? options.Provider;
    options.OutboxPath = Settings.ReadOverride(config, "Sms:OutboxPath") ?? options.OutboxPath;
    options.TextBee.Endpoint = Settings.ReadOverride(config, "Sms:TextBee:Endpoint") ?? options.TextBee.Endpoint;
    options.TextBee.ApiKey = Settings.ReadOverride(config, "Sms:TextBee:ApiKey") ?? options.TextBee.ApiKey;
    options.TextBee.DeviceId = Settings.ReadOverride(config, "Sms:TextBee:DeviceId") ?? options.TextBee.DeviceId;
});

var jwt = config.GetSection("Jwt").Get<JwtOptions>() ?? new JwtOptions();
if (Encoding.UTF8.GetByteCount(jwt.Key) < 32)
    throw new InvalidOperationException("Jwt:Key must be at least 32 bytes.");

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwt.Issuer,
            ValidateAudience = true,
            ValidAudience = jwt.Audience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.Key)),
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30)
        };

        // A token is a promise about the account, and the promise has to stay true while it is held. Deactivating
        // somebody stopped them signing in but left every token already issued to them working until it expired - up to
        // a working day of their diary, their enquiries and their desk. The account is checked here, once, where the
        // principal is built, so every route inherits the answer instead of each one remembering to ask.
        const string RefusalKey = "auth.refusal";
        options.Events = new JwtBearerEvents
        {
            OnTokenValidated = async context =>
            {
                // An owner is not a workspace user: his token carries the owner claim and no tenant, and his account
                // lives in another table with its own active flag. The lookup below would find no row and refuse a
                // good token, so this check has nothing to say about him and says nothing.
                if (context.Principal?.HasClaim(claim => claim.Type == Enhance.Api.Infrastructure.Tenancy.OwnerClaims.OwnerClaim) == true)
                    return;

                var claim = context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
                if (!Guid.TryParse(claim, out var userId))
                {
                    context.HttpContext.Items[RefusalKey] = "This token does not name an account.";
                    context.Fail("This token does not name an account.");
                    return;
                }

                var db = context.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
                var account = await db.Users.AsNoTracking()
                    .Where(user => user.Id == userId)
                    .Select(user => new { user.IsActive })
                    .FirstOrDefaultAsync(context.HttpContext.RequestAborted);

                if (account is null)
                {
                    context.HttpContext.Items[RefusalKey] = "This token names an account that no longer exists.";
                    context.Fail("This token names an account that no longer exists.");
                }
                else if (!account.IsActive)
                {
                    context.HttpContext.Items[RefusalKey] = "This account is no longer active. Ask a workspace admin to restore it.";
                    context.Fail("This account is no longer active. Ask a workspace admin to restore it.");
                }
            },
            // The sentence above is the point of the refusal, so it goes back to the caller instead of a bare
            // invalid_token. Only that sentence does: an expired or malformed token still answers a plain 401, because
            // the framework's own message about it is a diagnostic for us, not a sentence for whoever is holding it.
            OnChallenge = context =>
            {
                if (context.HttpContext.Items[RefusalKey] is string reason)
                {
                    context.Error = "invalid_token";
                    context.ErrorDescription = reason;
                }
                return Task.CompletedTask;
            }
        };
    });

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("Staff", p => p.RequireRole("Admin", "Manager", "Sales", "Editor"));
    options.AddPolicy("Admin", p => p.RequireRole("Admin"));
    // The operator's own account. Everything a workspace admin can do, plus the view across workspaces.
    options.AddPolicy("PlatformOwner", p => p.RequireRole("PlatformOwner"));
    // An owner's routes: a signed token that carries the owner claim, which no workspace token ever does. It is a named
    // policy rather than a bare RequireAuthorization so the manifest can say who the route answers to.
    options.AddPolicy("owner", p => p.RequireClaim(Enhance.Api.Infrastructure.Tenancy.OwnerClaims.OwnerClaim));
    options.AddPolicy("Manager", p => p.RequireRole("Admin", "Manager"));
    // The deal side: a contract carries both parties' names, identifiers and addresses, and the money, so it is read
    // by the people who work it. An Editor writes the site and has no business in a signed sale.
    options.AddPolicy("Advisor", p => p.RequireRole("Admin", "Manager", "Sales"));
});

builder.Services.AddScoped<TokenService>();
builder.Services.AddScoped<PasswordResetService>();
builder.Services.AddScoped<Enhance.Api.Features.Ownership.UnitRegister>();
builder.Services.AddScoped<Enhance.Api.Features.Ownership.PriceBook>();
builder.Services.AddScoped<Enhance.Api.Features.Ownership.AppointmentBook>();
builder.Services.AddScoped<Enhance.Api.Features.Ownership.OfferBook>();
builder.Services.AddScoped<Enhance.Api.Features.Ownership.LeadClaimBook>();
builder.Services.AddScoped<Enhance.Api.Features.Ownership.ExpirySweep>();
builder.Services.AddScoped<Enhance.Api.Features.Tenancy.WorkspaceFactory>();
builder.Services.AddScoped<Enhance.Api.Infrastructure.Subscriptions.EntitlementService>();
builder.Services.AddScoped<LanguageCatalog>();
builder.Services.AddScoped<Enhance.Api.Features.Admin.ITenantInfo, Enhance.Api.Common.TenantInfo>();
// The seed runs after the API is serving, never inside the startup window: see Data/SeedRunner.cs.
builder.Services.AddHostedService<Enhance.Api.Data.SeedRunner>();

// A production start with the development signing key would sign real tokens with a value that is in the
// repository. Fail loudly instead: this is the mistake a first deploy is most likely to make.
if (builder.Environment.IsProduction())
{
    var jwtKey = config["Jwt:Key"];
    if (string.IsNullOrWhiteSpace(jwtKey) || jwtKey.Length < 32 ||
        jwtKey == new JwtOptions().Key)
        throw new InvalidOperationException(
            "Jwt:Key is missing, too short, or still the development placeholder. Set Jwt__Key in the site's " +
            "environment variables before starting; the app will not sign tokens with a key that is in the repository.");
}

var storageProvider = config["Storage:Provider"] ?? "Local";
if (storageProvider.Equals("S3", StringComparison.OrdinalIgnoreCase))
{
    var s3 = config.GetSection("Storage:S3");
    var missing = new List<string>();
    foreach (var name in new[] { "Bucket", "ServiceUrl", "AccessKey", "SecretKey" })
        if (string.IsNullOrWhiteSpace(s3[name])) missing.Add($"Storage:S3:{name}");
    if (string.IsNullOrWhiteSpace(s3["PublicBaseUrl"]) && string.IsNullOrWhiteSpace(config["Storage:PublicBaseUrl"]))
        missing.Add("Storage:S3:PublicBaseUrl");
    if (missing.Count > 0)
        throw new InvalidOperationException(
            "Storage:Provider is S3 but these settings are empty: " + string.Join(", ", missing) +
            ". Set them from the deployment environment; the app will not start against an unconfigured bucket.");
    builder.Services.AddSingleton<IStorageService, S3StorageService>();
}
else
{
    builder.Services.AddSingleton<IStorageService, LocalStorageService>();
}

// The media store: Local writes to this host's disk for development, ImageKit holds QA and production. It is a
// separate switch from Storage:Provider so the move can ship with uploads still local and be turned on its own, after
// the existing files are copied across and each row's address has been checked.
builder.Services.Configure<Enhance.Api.Infrastructure.ImageKitOptions>(config.GetSection("Storage:ImageKit"));
if (string.Equals(config["Storage:MediaStore"], "ImageKit", StringComparison.OrdinalIgnoreCase))
{
    builder.Services.AddScoped<Enhance.Api.Infrastructure.Storage.IMediaStore>(sp =>
        new Enhance.Api.Infrastructure.Storage.ImageKitMediaStore(
            new HttpClient(),
            sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<Enhance.Api.Infrastructure.ImageKitOptions>>()));
}
else
{
    builder.Services.AddScoped<Enhance.Api.Infrastructure.Storage.IMediaStore,
        Enhance.Api.Infrastructure.Storage.LocalMediaStore>();
}

builder.Services.AddSingleton<ImagePipeline>();
builder.Services.AddSingleton<FfmpegRunner>();
builder.Services.AddScoped<MediaService>();
builder.Services.AddSingleton<CampaignQueue>();
builder.Services.AddHostedService<CampaignWorker>();

// Hangfire carries the scheduled report. It needs one storage for the whole platform, so on SQL Server it uses the
// platform connection; where the application runs on SQLite (development and the test suite) it uses an in-memory
// store, because the recurring job is registered again on every start and there is nothing to survive a restart.
builder.Services.AddHangfire(hangfire => hangfire
    .UseStorage(ReportStorage(config))
    .UseRecommendedSerializerSettings());
builder.Services.AddHangfireServer(options =>
{
    options.WorkerCount = 1;
    options.ServerName = "enhance-reports";
});
builder.Services.AddScoped<ReportDeliveryJob>();
builder.Services.AddHostedService<UploadCleanupService>();
builder.Services.AddScoped<Enhance.Api.Infrastructure.Leads.LeadRoutingService>();
builder.Services.AddSingleton<Enhance.Api.Features.Viewings.ViewingSchedule>();
builder.Services.AddSingleton<Enhance.Api.Infrastructure.Pdf.ContractPdfWriter>();
builder.Services.AddHostedService<Enhance.Api.Infrastructure.Leads.LeadFollowUpWorker>();

builder.Services.AddScoped<IEmailSender>(sp =>
{
    var options = sp.GetRequiredService<IOptions<EmailOptions>>().Value;
    // Three senders behind one interface: a provider's HTTPS API for real campaigns, SMTP for a mailbox, and the file
    // outbox when neither is configured, so nothing here can reach the network by accident.
    if (options.Provider.Equals("Api", StringComparison.OrdinalIgnoreCase))
        return ActivatorUtilities.CreateInstance<ApiEmailSender>(sp);
    return options.Provider.Equals("Smtp", StringComparison.OrdinalIgnoreCase)
        ? ActivatorUtilities.CreateInstance<SmtpEmailSender>(sp)
        : ActivatorUtilities.CreateInstance<FileEmailSender>(sp);
});

// One SMS sender behind one interface, chosen by configuration and nothing else. "None" is the default and it is a
// real answer: the reset then completes on the email link alone, and the route says so in the log rather than
// promising a code that has nowhere to go.
builder.Services.AddScoped<Enhance.Api.Infrastructure.Sms.ISmsSender>(sp =>
{
    var options = sp.GetRequiredService<IOptions<SmsOptions>>().Value;
    if (options.Provider.Equals("TextBee", StringComparison.OrdinalIgnoreCase))
        return ActivatorUtilities.CreateInstance<Enhance.Api.Infrastructure.Sms.TextBeeSmsSender>(sp);
    return options.Provider.Equals("File", StringComparison.OrdinalIgnoreCase)
        ? ActivatorUtilities.CreateInstance<Enhance.Api.Infrastructure.Sms.FileSmsSender>(sp)
        : ActivatorUtilities.CreateInstance<Enhance.Api.Infrastructure.Sms.NoSmsSender>(sp);
});

// The panel writes App Settings one origin at a time (Cors__AllowedOrigins__0, __1). A single un-indexed
// Cors__AllowedOrigins holding a comma-separated list is the mistake everybody makes once, and plain binding drops it
// on the floor without a word, because the section then has children as well as a value. Read both forms, and drop a
// value that is not an origin with a loud line instead of throwing during startup: a bad CORS entry must not be able
// to take the site down.
var corsSection = config.GetSection("Cors:AllowedOrigins");
var corsCandidates = (corsSection.Get<string[]>() ?? Array.Empty<string>())
    .Concat((corsSection.Value ?? string.Empty).Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
    // The flattened spellings a panel can produce: Cors_AllowedOrigins_0, Cors_AllowedOrigins_1, and so on.
    .Concat(Enumerable.Range(0, 10)
        .Select(i => config[$"Cors_AllowedOrigins_{i}"])
        .Where(v => !string.IsNullOrWhiteSpace(v))
        .Select(v => v!));
var origins = new List<string>();
var rejectedOrigins = new List<string>();
foreach (var raw in corsCandidates)
{
    var candidate = raw.Trim().Trim('"').TrimEnd('/');
    if (candidate.Length == 0) continue;
    if (Uri.TryCreate(candidate, UriKind.Absolute, out var parsed)
        && (parsed.Scheme == Uri.UriSchemeHttp || parsed.Scheme == Uri.UriSchemeHttps)
        && parsed.AbsolutePath == "/")
    {
        var origin = $"{parsed.Scheme}://{parsed.Authority}";
        if (!origins.Contains(origin, StringComparer.OrdinalIgnoreCase)) origins.Add(origin);
    }
    else rejectedOrigins.Add(candidate);
}
if (origins.Count == 0) origins.Add("http://localhost:4200");
builder.Services.AddCors(options => options.AddDefaultPolicy(policy =>
    policy.WithOrigins(origins.ToArray()).AllowAnyHeader().AllowAnyMethod()));

builder.Services.AddProblemDetails();


// Nothing stopped a script from trying a thousand passwords a minute, and nothing stopped one from filling the
// public forms. These are ceilings on the few routes an anonymous caller can reach, per address, from configuration
// so an operator can tighten them without a deploy.
var loginPerMinute = config.GetValue("RateLimiting:LoginPerMinute", 100);
var signupPerHour = config.GetValue("RateLimiting:SignupPerHour", 20);
var publicPerMinute = config.GetValue("RateLimiting:PublicPerMinute", 60);
// The two anonymous writes on the public site - an enquiry and a booking - are one ceiling, counted together,
// because they are the same harm in two shapes: a script writing rows and sending notifications to people who never
// asked. A per-minute number was the wrong shape for the traffic that found this: twenty bookings arrived in 29.4
// seconds from twenty addresses, so no minute ever held more than one request from any of them, and a burst of
// forty-one a minute paced at the endpoint's own latency never tripped a thirty-a-minute ceiling either. Twelve
// writes per ten minutes from one address leaves a visitor's own second enquiry alone, still lets a shared office
// address submit a morning's worth, and trips a script at its eleventh write however slowly it paces itself.
const int publicWritesDefault = 12;
// Asking for a reset link is a write to somebody else's inbox, and guessing at a six digit code is a few million
// requests. Both are ceilings on one address, low by default because nothing legitimate needs more.
var passwordPerHour = config.GetValue("RateLimiting:PasswordPerHour", 5);
var passwordCodePerHour = config.GetValue("RateLimiting:PasswordCodePerHour", 10);
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, ct) =>
    {
        // Say how long, not just "later". A ceiling ten minutes wide that answers "try again in a minute" sends the
        // visitor back into the same refusal, and a buyer reading it has been told nothing they can act on. The
        // limiter's own lease carries the wait, so the answer and the Retry-After header agree.
        var wait = TimeSpan.FromMinutes(1);
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter) && retryAfter > TimeSpan.Zero)
            wait = retryAfter;
        context.HttpContext.Response.Headers.RetryAfter = ((int)Math.Ceiling(wait.TotalSeconds)).ToString();
        // The content type has to be named here: WriteAsJsonAsync stamps application/json over whatever the response
        // already carried, so the problem+json this promised was never what a client actually received.
        await context.HttpContext.Response.WriteAsJsonAsync(new
        {
            type = "https://httpstatuses.io/429",
            title = "Too many requests",
            detail = wait < TimeSpan.FromMinutes(2)
                ? "Too many requests from this connection. Please try again in a minute."
                : $"Too many requests from this connection. Please try again in about {(int)Math.Ceiling(wait.TotalMinutes)} minutes.",
            status = 429
        }, options: null, contentType: "application/problem+json", ct);
    };

    static string Address(HttpContext http) => http.Connection.RemoteIpAddress?.ToString() ?? "unknown";

    options.AddPolicy("login", http => RateLimitPartition.GetFixedWindowLimiter("login:" + Address(http),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = loginPerMinute, Window = TimeSpan.FromMinutes(1) }));
    options.AddPolicy("signup", http => RateLimitPartition.GetFixedWindowLimiter("signup:" + Address(http),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = signupPerHour, Window = TimeSpan.FromHours(1) }));
    options.AddPolicy("public", http => RateLimitPartition.GetFixedWindowLimiter("public:" + Address(http),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = publicPerMinute, Window = TimeSpan.FromMinutes(1) }));
    // Sliding rather than fixed: a fixed window can be spent twice across its boundary, and the traffic this stops
    // was measured doing exactly that - sixty-two requests in thirty-five seconds, then admitted because the boundary
    // rolled underneath. Sliding, the ceiling holds wherever the burst starts.
    options.AddPolicy("publicWrites", http => RateLimitPartition.GetSlidingWindowLimiter(
        "publicWrites:" + Address(http),
        _ => new SlidingWindowRateLimiterOptions
        {
            // Read when the ceiling is first needed rather than frozen in at start-up, so the number an operator sets
            // in configuration is the number the process uses.
            PermitLimit = config.GetValue("RateLimiting:PublicWritesPerTenMinutes", publicWritesDefault),
            Window = TimeSpan.FromMinutes(10),
            SegmentsPerWindow = 6,
            QueueLimit = 0
        }));
    options.AddPolicy("password", http => RateLimitPartition.GetFixedWindowLimiter("password:" + Address(http),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = passwordPerHour, Window = TimeSpan.FromHours(1) }));
    options.AddPolicy("passwordCode", http => RateLimitPartition.GetFixedWindowLimiter("passwordcode:" + Address(http),
        _ => new FixedWindowRateLimiterOptions { PermitLimit = passwordCodePerHour, Window = TimeSpan.FromHours(1) }));
});
// The booking form's own ceilings: the route policy counts the address, these count the person asking, so a
// shared address cannot turn one stranger into thirty appointments. Singleton because the windows have to live
// across requests, and the limiter is thread safe.
builder.Services.AddSingleton<Enhance.Api.Features.Viewings.ViewingBookingLimiter>();
builder.Services.AddEndpointsApiExplorer();
var swaggerEnabled = config.GetValue("Swagger:Enabled", true);
if (swaggerEnabled) builder.Services.AddSwaggerGen();

builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    o.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
    // A scalar sent as a string that does not parse becomes its type's default, so the endpoint's own rules answer
    // "propertyId is required." instead of the framework answering a bare 400 with no field named. The reasoning is
    // in LenientScalarConverter; the short version is that validation is the only place this API can say which field.
    o.SerializerOptions.Converters.Add(new LenientScalarConverter());
    // JSON is data, and it is served with a JSON content type and nosniff. Escaping markup as well costs a few
    // bytes and means a stored payload stays inert even if something later renders the body as a page.
    o.SerializerOptions.Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Default;
});

builder.Services.Configure<FormOptions>(o => o.MultipartBodyLengthLimit = 209_715_200);
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = 209_715_200);


// Session and antiforgery keys live in memory by default, so every restart signs everybody out and invalidates the
// tokens already handed out. Keep them in the site folder instead. A folder we cannot write must not stop the site:
// if this throws, the keys stay in memory exactly as they were before.
try
{
    var keysDirectory = new DirectoryInfo(Path.Combine(builder.Environment.ContentRootPath, "DataProtection-Keys"));
    keysDirectory.Create();
    builder.Services.AddDataProtection()
        .SetApplicationName("Enhance")
        .PersistKeysToFileSystem(keysDirectory);
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Could not prepare the DataProtection key folder; keys will stay in memory: {ex.Message}");
}

var app = builder.Build();

{
    var mail = config.GetSection("Email");
    app.Logger.LogWarning(
        "Mail settings in effect: provider {Provider}, host {Host}, port {Port}, starttls {StartTls}, user set {UserSet}, password set {PasswordSet}, from {From}",
        Enhance.Api.Infrastructure.Configuration.Settings.ReadOverride(config, "Email:Provider") ?? "File",
        Enhance.Api.Infrastructure.Configuration.Settings.ReadOverride(config, "Email:Smtp:Host") ?? "(none)",
        Enhance.Api.Infrastructure.Configuration.Settings.ReadOverrideInt(config, "Email:Smtp:Port") ?? 0,
        Enhance.Api.Infrastructure.Configuration.Settings.ReadOverrideBool(config, "Email:Smtp:UseStartTls") ?? true,
        !string.IsNullOrWhiteSpace(Enhance.Api.Infrastructure.Configuration.Settings.ReadOverride(config, "Email:Smtp:UserName")),
        !string.IsNullOrWhiteSpace(Enhance.Api.Infrastructure.Configuration.Settings.ReadOverride(config, "Email:Smtp:Password")),
        Enhance.Api.Infrastructure.Configuration.Settings.ReadOverride(config, "Email:FromAddress") ?? "(default)");
}


var storageOptions = app.Services.GetRequiredService<IOptions<StorageOptions>>().Value;
// Trimmed, not just stripped of the trailing slash: a value pasted into a host panel with a trailing space or a
// newline builds a URL no browser or mail client can open, and that failure looks identical to a missing file.
var storagePublicUrl = storageOptions.PublicBaseUrl.Trim().TrimEnd('/');

// The mark in the header of every email is served from the media route, so it has to exist where that route looks.
// The repository ships it beside the site and the first start copies it into storage, because a database that has
// never had a logo uploaded must still produce a finished header. The URL is set only once the file is really
// there: a broken image in the first thing every reader sees is worse than the wordmark on its own.
const string markRelative = "brand/mark.png";
var markUrl = $"{storagePublicUrl}/media/{markRelative}";
// The mark is served with a week-long cache and mail clients proxy images through their own, so its address carries a
// fingerprint of the bytes: a corrected file gets a new address in every message that follows it, and messages already
// sent keep the address they were sent with.
var shippedMark = Path.GetFullPath(Path.Combine(app.Environment.ContentRootPath, "wwwroot", markRelative));
var markVersion = File.Exists(shippedMark)
    ? await Enhance.Api.Infrastructure.Storage.BrandMarkFile.VersionAsync(shippedMark)
    : null;
var versionedMarkUrl = markVersion is null ? markUrl : $"{markUrl}?v={markVersion}";

if (storageOptions.Provider.Equals("S3", StringComparison.OrdinalIgnoreCase))
{
    if (Enhance.Api.Infrastructure.Email.EmailTemplates.IsFetchableMark(versionedMarkUrl))
        Enhance.Api.Infrastructure.Email.EmailTemplates.LogoUrl = versionedMarkUrl;
}
else
{
    var markPath = Path.GetFullPath(Path.Combine(app.Environment.ContentRootPath, storageOptions.LocalRoot, markRelative));
    var shipped = Path.GetFullPath(Path.Combine(app.Environment.ContentRootPath, "wwwroot", markRelative));
    // Compared by hash rather than by existence: a host that has started once already has an older mark on disk, and a
    // copy-only-when-missing rule would leave it there for ever, so a corrected file would never reach it.
    if (await Enhance.Api.Infrastructure.Storage.BrandMarkFile.EnsureAsync(shipped, markPath))
        app.Logger.LogInformation("Brand mark updated from the build at {Path}", markPath);
    if (File.Exists(markPath) && Enhance.Api.Infrastructure.Email.EmailTemplates.IsFetchableMark(versionedMarkUrl))
        Enhance.Api.Infrastructure.Email.EmailTemplates.LogoUrl = versionedMarkUrl;
}
if (!storageOptions.Provider.Equals("S3", StringComparison.OrdinalIgnoreCase))
{
    var root = Path.GetFullPath(Path.Combine(app.Environment.ContentRootPath, storageOptions.LocalRoot));
    Directory.CreateDirectory(root);
    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = new PhysicalFileProvider(root),
        RequestPath = "/media",
        OnPrepareResponse = ctx => ctx.Context.Response.Headers.CacheControl = "public,max-age=604800"
    });
}

// Said out loud on every start, because a browser blocked by CORS looks exactly like an empty site and this line
// settles it in one look at the log.
app.Logger.LogWarning("CORS allows these origins: {Origins}", string.Join(", ", origins));
if (rejectedOrigins.Count > 0)
    app.Logger.LogError("These Cors:AllowedOrigins entries are not origins and were ignored: {Origins}", string.Join(", ", rejectedOrigins));

app.UseExceptionHandler();
app.UseStatusCodePages();

// Headers a browser needs before it can trust anything this API says. JSON answers are told they may not load
// anything at all, which is what makes a stored payload harmless if a client ever renders it as a document; the
// media route is exempt because it serves images and video on purpose.
app.Use(async (context, next) =>
{
    var headers = context.Response.Headers;
    headers["X-Content-Type-Options"] = "nosniff";
    headers["X-Frame-Options"] = "DENY";
    headers["Referrer-Policy"] = "no-referrer";
    headers["Permissions-Policy"] = "geolocation=(), microphone=(), camera=()";
    if (context.Request.Path.StartsWithSegments("/api"))
        headers["Content-Security-Policy"] = "default-src 'none'; frame-ancestors 'none'; base-uri 'none'";

    // A workspace read is one person's answer at one moment - who owns an enquiry, what a unit's status is - and no
    // copy of it may be served later. Nothing in this API sets a cache header of its own, so without this a browser is
    // free to reuse a list by its own rules, and a manager then acts on the owner a row had an hour ago. The public
    // reads are untouched: they are the same for everybody, and the page they feed is cached on purpose.
    if (context.Request.Path.StartsWithSegments("/api/admin"))
        headers["Cache-Control"] = "no-store";

    await next();
});

app.UseCors();
app.UseRateLimiter();
app.UseMiddleware<TenantResolutionMiddleware>();
if (swaggerEnabled)
{
    app.UseSwagger();
    app.UseSwaggerUI(c => c.SwaggerEndpoint("/swagger/v1/swagger.json", "Enhance API v1"));
}
app.UseAuthentication();
app.UseMiddleware<TenantBindingMiddleware>();
app.UseAuthorization();

await DatabaseInitializer.InitializeAsync(app.Services, config, app.Logger);

var api = app.MapGroup("/api");
api.MapGet("/health", (Enhance.Api.Data.StartupState startup) => Results.Ok(new
{
    status = startup.Problems.Count == 0 ? "ok" : "degraded",
    problems = startup.Problems,
    // The exact string every email header will put in its img src, so "the logo is broken" can be checked against
    // what this process really built rather than against what the panel says the setting is.
    emailLogo = Enhance.Api.Infrastructure.Email.EmailTemplates.LogoUrl,
    service = "enhance-api",
    version = typeof(Program).Assembly.GetName().Version?.ToString() ?? "1.0.0",
    timeUtc = DateTimeOffset.UtcNow
}));

api.MapAuthEndpoints();
api.MapOwnerAuthEndpoints();
api.MapOwnerUnitEndpoints();
api.MapUnitAccessEndpoints();
api.MapOwnerPriceEndpoints();
api.MapPasswordResetEndpoints();
api.MapSignupEndpoints();
api.MapTenantBulkEndpoints();
api.MapTenantProfileEndpoints();
api.MapPropertyEndpoints();
api.MapProjectEndpoints();
api.MapDeveloperEndpoints();
api.MapMediaEndpoints();
api.MapUnitLinkEndpoints();
api.MapMetaEndpoints();
api.MapBuildInfoEndpoints();
api.MapMatchEndpoints();
api.MapLeadEndpoints();
api.MapViewingEndpoints();
api.MapAppointmentEndpoints();
api.MapContractEndpoints();
api.MapSalesEndpoints();
api.MapContentEndpoints();
api.MapAdminContentEndpoints();
api.MapAdminEndpoints();
api.MapHeroEndpoints();
api.MapPlatformHeroEndpoints();
api.MapPlatformPageEndpoints();
api.MapTeamEndpoints();
api.MapCampaignEndpoints();
api.MapUnsubscribeEndpoints();
api.MapEmailEventEndpoints();
api.MapPermissionEndpoints();
api.MapPermissionAdminEndpoints();
api.MapAvatarEndpoints();
api.MapReportEndpoints();
api.MapReportScheduleEndpoints();
api.MapPlatformEndpoints();
api.MapFirstOwnerEndpoints();
api.MapBillingEndpoints();
api.MapChunkedUploadEndpoints();

// The report schedule: one job, once a day, that asks every workspace whether a period closed today. The Hangfire
// dashboard is deliberately not exposed: it would be a single login in front of a platform that holds many workspaces.
//
// This call connects to the storage now, and Hangfire creates its own schema on that first connection. On SQL Server a
// login without DDL rights, or a database that is briefly unreachable, would throw here, before the API ever listens,
// and IIS would answer every route with 500.30. The database initializer already follows the rule that a startup step
// failure is logged and reported instead of ending the process; the report schedule follows it too, so a workspace
// without the report still has a site.
try
{
    app.Services.GetRequiredService<IRecurringJobManager>().AddOrUpdate<ReportDeliveryJob>(
        "reports-periodic", job => job.RunScheduled(), Cron.Daily(5), new RecurringJobOptions { TimeZone = TimeZoneInfo.Utc });
}
catch (Exception ex)
{
    app.Logger.LogError(ex, "The scheduled report could not be registered. The API keeps serving and /api/health reports it.");
    app.Services.GetRequiredService<StartupState>().Fail("report schedule", ex);
}

app.Run();

static JobStorage ReportStorage(IConfiguration config)
{
    var provider = config["Database:Provider"] ?? "Sqlite";
    if (provider.Equals("SqlServer", StringComparison.OrdinalIgnoreCase))
    {
        var connection = config.GetConnectionString("SqlServer");
        if (!string.IsNullOrWhiteSpace(connection)) return new SqlServerStorage(connection);
    }
    return new InMemoryStorage();
}

public partial class Program;
