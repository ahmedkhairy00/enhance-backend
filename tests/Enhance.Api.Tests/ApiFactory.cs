using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Domain.Validation;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// One application, started once for the whole suite, on its own SQLite file and its own storage folder.
///
/// The suite runs against whatever provider <c>TEST_DB_PROVIDER</c> names: SQLite by default, because a sandbox
/// has no SQL Server, and <c>TEST_SQLSERVER_CONNECTION</c> to point the same tests at a real SQL Server instance.
/// Nothing in the tests knows which one is in use: they talk HTTP.
///
/// The application seeds itself exactly as it does in production (plans, languages, the owner's workspace, the
/// admin account, the catalogue), with the demo workspaces switched off so the fixture knows every workspace
/// that exists. Signup then adds a second workspace, which is what the tenant boundary tests need.
/// </summary>
public sealed class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string AdminEmail = "admin@alpha.local";
    public const string AdminPassword = "Test-Admin-Pass1";
    public const string MemberPassword = "Test-Member-Pass1";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "enhance-tests-" + Guid.NewGuid().ToString("N"));

    /// <summary>Where the file sender writes the messages a test expects to be sent. Empty SMTP means an .eml here.</summary>
    public string OutboxPath => Path.Combine(_root, "outbox");

    /// <summary>Where the file SMS sender writes the code messages, so a test can read the code back.</summary>
    public string SmsOutboxPath => Path.Combine(_root, "sms");

    /// <summary>The seeded owner's workspace: full catalogue, every role, the operator's own account.</summary>
    /// <summary>The key the provider callbacks carry in the suite. A real workspace sets its own or leaves it empty.</summary>
    public const string EmailEventsKey = "test-events-key";

    /// <summary>The bootstrap key the first-owner tests use. Configuration only: production never sees this value.</summary>
    public const string FirstOwnerKey = "test-first-owner-key";

    public const string AlphaSlug = "alpha";

    /// <summary>A workspace created by public signup, used as "somebody else" in every boundary test.</summary>
    public const string BetaSlug = "beta-realty";
    public const string BetaEmail = "beta@beta.local";

    public string OperatorToken { get; private set; } = string.Empty;
    public string AlphaAdminToken { get; private set; } = string.Empty;
    public string BetaAdminToken { get; private set; } = string.Empty;
    public string ManagerToken { get; private set; } = string.Empty;
    public string SalesToken { get; private set; } = string.Empty;
    public string EditorToken { get; private set; } = string.Empty;
    public string CustomerToken { get; private set; } = string.Empty;

    public Guid AlphaTenantId { get; private set; }
    public Guid BetaTenantId { get; private set; }

    public HttpClient Client() => CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    public async Task InitializeAsync()
    {
        ConfigureEnvironment();
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(Path.Combine(_root, "storage"));
        Directory.CreateDirectory(Path.Combine(_root, "outbox"));

        // Touching the server starts it, runs the schema step and the seeder.
        using var client = Client();
        await WaitForAsync(async () =>
        {
            var response = await client.GetAsync("/api/health");
            return response.IsSuccessStatusCode;
        });

        // The seed runs after the API starts listening, so wait for the account it creates.
        await WaitForAsync(async () =>
        {
            var login = await PostAsync(client, "/api/auth/login", new { email = AdminEmail, password = AdminPassword });
            return login.IsSuccessStatusCode;
        }, TimeSpan.FromSeconds(120));

        // And then wait for the seed to finish. The account above is created early in the seed; the catalogue's
        // photographs come after it and go through the image pipeline one at a time, so the platform's storage figure
        // keeps growing for a while after the API answers. A test that reads the console's totals is only measuring
        // the product once nothing is writing under it, which is what the suite starts against from here on.
        await WaitForAsync(() => Task.FromResult(SeedSettled()), TimeSpan.FromSeconds(180));

        OperatorToken = await TokenAsync(client, AdminEmail, AdminPassword);
        var me = await GetJsonAsync(client, "/api/auth/me", OperatorToken);
        AlphaTenantId = me.GetProperty("tenant").GetProperty("id").GetGuid();

        // A second workspace, from public signup, so "another workspace" is a real one and not a made-up id.
        var signup = await PostAsync(client, "/api/auth/signup", new
        {
            companyName = "Beta Realty",
            fullName = "Beta Owner",
            email = BetaEmail,
            password = MemberPassword
        });
        signup.EnsureSuccessStatusCode();
        BetaAdminToken = await TokenAsync(client, BetaEmail, MemberPassword);
        var betaMe = await GetJsonAsync(client, "/api/auth/me", BetaAdminToken);
        BetaTenantId = betaMe.GetProperty("tenant").GetProperty("id").GetGuid();

        AlphaAdminToken = OperatorToken;
        ManagerToken = await CreateMemberAsync(client, "manager@alpha.local", "Manager");
        SalesToken = await CreateMemberAsync(client, "sales@alpha.local", "Sales");
        EditorToken = await CreateMemberAsync(client, "editor@alpha.local", "Editor");
        CustomerToken = await CreateMemberAsync(client, "customer@alpha.local", "Customer");

        // The suite creates accounts as it goes. Growth allows 15 in a workspace, so both workspaces are moved to the
        // top plan here; the cap itself is proved on its own workspace in PlanLimitTests.
        await MoveToTopPlanAsync();
    }

    /// <summary>Move one workspace onto a named plan, so a limit can be proved on a workspace that is really capped.</summary>
    public async Task MoveTenantToPlanAsync(Guid tenantId, string planCode)
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var plan = await db.Plans.FirstAsync(p => p.Code == planCode);
        foreach (var subscription in await db.Subscriptions.IgnoreQueryFilters()
                     .Where(s => s.TenantId == tenantId).ToListAsync())
        {
            subscription.PlanId = plan.Id;
            subscription.Status = SubscriptionStatus.Active;
            subscription.TrialEndsAt = null;
        }
        await db.SaveChangesAsync();
    }

    private async Task MoveToTopPlanAsync()
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var plan = await db.Plans.OrderByDescending(p => p.SortOrder).FirstAsync();
        // The suite creates a person in every test that needs one, and by the time the phone tests add their own member
        // the top plan's seats are already spoken for: a workspace that runs out mid-suite fails tests that have
        // nothing to do with the one that took the last seat. The cap itself is proved on its own workspace in
        // PlanLimitTests, so the top plan is given room here rather than an exact number.
        if (plan.MaxUsers < 200)
        {
            plan.MaxUsers = 200;
            await db.SaveChangesAsync();
        }
        foreach (var subscription in await db.Subscriptions.IgnoreQueryFilters()
                     .Where(s => s.TenantId == AlphaTenantId).ToListAsync())
        {
            subscription.PlanId = plan.Id;
            subscription.Status = SubscriptionStatus.Active;
        }
        await db.SaveChangesAsync();
    }

    private TestResources? _resources;

    /// <summary>Created once for the suite; every test that needs "a row in the other workspace" uses these ids.</summary>
    public async Task<TestResources> ResourcesAsync()
    {
        if (_resources is not null) return _resources;
        using var client = Client();
        using var api = new Api(this);

        var alphaProperty = await ReadFirstIdAsync(api, "/api/admin/properties", OperatorToken, AlphaSlug);
        var alphaProject = await ReadFirstIdAsync(api, "/api/admin/projects", OperatorToken, AlphaSlug);
        var alphaUser = await ReadFirstIdAsync(api, "/api/admin/users", OperatorToken, AlphaSlug);

        var betaProperty = await CreateAsync(api, "/api/admin/properties", BetaAdminToken, BetaSlug, new
        {
            title = "Beta Villa", description = "A villa in Beta", type = "villa", status = "available",
            price = 1_500_000m, currency = "EGP", bedrooms = 3, bathrooms = 2, areaSqm = 220.0,
            city = "Cairo", district = "New Cairo", isPublished = true, isFeatured = false, features = new[] { "Garden" }
        });
        var betaProject = await CreateAsync(api, "/api/admin/projects", BetaAdminToken, BetaSlug, new
        {
            name = "Beta Compound", description = "A compound in Beta", city = "Cairo", district = "New Cairo",
            developer = "Beta Developer", isPublished = true, isFeatured = false
        });

        // Leads arrive the way a visitor's do: through the public endpoint, anonymously, on that workspace's address.
        await api.PostAsync("/api/leads", new { name = "Alpha Visitor", email = "visitor@alpha.local", message = "Hello alpha" },
            slug: AlphaSlug);
        await api.PostAsync("/api/leads", new { name = "Beta Visitor", email = "visitor@beta.local", message = "Hello beta" },
            slug: BetaSlug);
        var alphaLead = await ReadFirstIdAsync(api, "/api/admin/leads", OperatorToken, AlphaSlug);
        var betaLead = await ReadFirstIdAsync(api, "/api/admin/leads", BetaAdminToken, BetaSlug);

        var betaCampaign = await CreateAsync(api, "/api/admin/campaigns", BetaAdminToken, BetaSlug, new
        {
            name = "Beta Campaign", subject = "Beta news", htmlBody = "<p>Hello</p>", audience = "everyone"
        });
        var betaUpload = await CreateAsync(api, "/api/admin/uploads", BetaAdminToken, BetaSlug, new
        {
            fileName = "beta.jpg", contentType = "image/jpeg", sizeBytes = 2048
        });

        var betaMe = await api.GetAsync("/api/auth/me", BetaAdminToken);
        var betaUserId = (await betaMe.BodyAsync()).GetProperty("id").GetGuid();

        _resources = new TestResources
        {
            AlphaPropertyId = alphaProperty, BetaPropertyId = betaProperty,
            AlphaProjectId = alphaProject, BetaProjectId = betaProject,
            AlphaLeadId = alphaLead, BetaLeadId = betaLead,
            BetaCampaignId = betaCampaign, BetaUploadId = betaUpload,
            AlphaUserId = alphaUser, BetaUserId = betaUserId
        };
        return _resources;
    }

    private static async Task<Guid> ReadFirstIdAsync(Api api, string path, string token, string slug)
    {
        var response = await api.GetAsync(path, token, slug);
        var body = await response.BodyAsync();
        Assert.True(response.IsSuccessStatusCode, $"GET {path} answered {(int)response.StatusCode}: {body}");
        return body.FirstId();
    }

    private static async Task<Guid> CreateAsync(Api api, string path, string token, string slug, object payload)
    {
        var response = await api.PostAsync(path, payload, token, slug);
        var body = await response.BodyAsync();
        Assert.True(response.IsSuccessStatusCode, $"POST {path} answered {(int)response.StatusCode}: {body}");
        return body.GetProperty("id").GetGuid();
    }

    public new async Task DisposeAsync()
    {
        await base.DisposeAsync();
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, true);
        }
        catch (IOException)
        {
            // a leftover file on a Windows runner is not worth failing a suite over
        }
    }

    /// <summary>
    /// The application reads several settings while its builder is being created (the JWT key that signs tokens is
    /// captured before the host exists), so a factory that only adds configuration later would sign tokens with one
    /// key and validate them with another. These are process environment variables instead, set before the first
    /// host is built, which is exactly how the deployment configures the application.
    /// </summary>
    private void ConfigureEnvironment()
    {
        var sqlServer = Environment.GetEnvironmentVariable("TEST_SQLSERVER_CONNECTION");
        var useSqlServer = string.Equals(Environment.GetEnvironmentVariable("TEST_DB_PROVIDER"), "SqlServer",
                               StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(sqlServer);

        Set("Database__Provider", useSqlServer ? "SqlServer" : "Sqlite");
        Set("ConnectionStrings__Sqlite", $"Data Source={Path.Combine(_root, "tests.db")}");
        if (useSqlServer) Set("ConnectionStrings__SqlServer", sqlServer!);
        Set("Storage__LocalRoot", Path.Combine(_root, "storage"));
        Set("Jwt__Key", "test-signing-key-0123456789-0123456789-0123456789");
        Set("Jwt__ExpiryMinutes", "120");
        // The owner's workspace and its catalogue come from the seeder; the demo workspaces would make the set of
        // workspaces unpredictable, so they stay off.
        // The first-owner route exists only when a key is configured, so the suite configures one. The test that
        // proves it is absent builds its own host with the key empty.
        Set("Setup__FirstOwnerKey", FirstOwnerKey);
        Set("Seed__Enabled", "true");
        Set("Seed__DemoTenants", "false");
        Set("Seed__AdminPassword", AdminPassword);
        Set("Seed__AdminEmail", AdminEmail);
        Set("Tenancy__DefaultSlug", AlphaSlug);
        Set("Swagger__Enabled", "false");
        Set("Email__Provider", "File");
        Set("Email__OutboxPath", Path.Combine(_root, "outbox"));
        Set("Email__EventsKey", EmailEventsKey);
        Set("Cors__AllowedOrigins__0", "http://localhost:4200");
        Set("Billing__TrialDays", "14");
        Set("Billing__TrialPlanCode", "growth");
        // Every request in the suite arrives from one address, so the per-address public limits (30 enquiries a
        // minute, 20 signups an hour) would be spent by the suite itself rather than by anything under test. They
        // stay in the application; the harness lifts them so a test measures its own subject.
        Set("RateLimiting__LoginPerMinute", "100000");
        Set("RateLimiting__LeadsPerMinute", "100000");
        Set("RateLimiting__ViewingsPerMinute", "100000");
        Set("RateLimiting__PublicPerMinute", "100000");
        Set("RateLimiting__SignupPerHour", "100000");
        Set("RateLimiting__PasswordPerHour", "100000");
        Set("RateLimiting__PasswordCodePerHour", "100000");
        // The code step is exercised through a file outbox, never a real gateway: the suite makes no network call.
        Set("Sms__Provider", "File");
        Set("Sms__OutboxPath", Path.Combine(_root, "sms"));
        Set("ASPNETCORE_ENVIRONMENT", "Testing");
    }

    private static void Set(string key, string value) => Environment.SetEnvironmentVariable(key, value);

    protected override void ConfigureWebHost(IWebHostBuilder builder) => builder.UseEnvironment("Testing");

    /// <summary>True once the content seed has finished, given up or been cut off by shutdown.</summary>
    private bool SeedSettled() =>
        Services.GetRequiredService<StartupState>().Seed is "finished" or "failed" or "stopped";

    private static async Task WaitForAsync(Func<Task<bool>> condition, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(90));
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                if (await condition()) return;
            }
            catch (HttpRequestException)
            {
                // server not up yet
            }
            await Task.Delay(250);
        }
        throw new TimeoutException("The test application never became ready.");
    }

    private static HttpRequestMessage Request(HttpMethod method, string path, string? token, string? slug, object? body)
    {
        var request = new HttpRequestMessage(method, path);
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (slug is not null) request.Headers.Host = $"{slug}.runasp.net";
        if (body is not null) request.Content = JsonContent.Create(body);
        return request;
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string path, object body)
    {
        using var request = Request(HttpMethod.Post, path, null, null, body);
        return await client.SendAsync(request);
    }

    public static async Task<string> TokenAsync(HttpClient client, string email, string password)
    {
        using var request = Request(HttpMethod.Post, "/api/auth/login", null, null, new { email, password });
        var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("token").GetString()!;
    }

    private static async Task<JsonElement> GetJsonAsync(HttpClient client, string path, string token)
    {
        using var request = Request(HttpMethod.Get, path, token, null, null);
        var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
    }

    private async Task<string> CreateMemberAsync(HttpClient client, string email, string role)
    {
        using var request = Request(HttpMethod.Post, "/api/admin/users", AlphaAdminToken, AlphaSlug, new
        {
            email,
            fullName = role + " Person",
            password = MemberPassword,
            role
        });
        var response = await client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        return await TokenAsync(client, email, MemberPassword);
    }
}

/// <summary>One row of each kind in each of the two workspaces, so "somebody else's id" is a real id everywhere.</summary>
public sealed class TestResources
{
    public Guid AlphaPropertyId { get; init; }
    public Guid BetaPropertyId { get; init; }
    public Guid AlphaProjectId { get; init; }
    public Guid BetaProjectId { get; init; }
    public Guid AlphaLeadId { get; init; }
    public Guid BetaLeadId { get; init; }
    public Guid BetaCampaignId { get; init; }
    public Guid BetaUploadId { get; init; }
    public Guid AlphaUserId { get; init; }
    public Guid BetaUserId { get; init; }
}

/// <summary>One instance of the application for every test class in the collection, run one class at a time.</summary>
[CollectionDefinition(Name)]
public sealed class ApiCollection : ICollectionFixture<ApiFactory>
{
    public const string Name = "api";
}
