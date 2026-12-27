using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// Step 10 of the plan: a workspace from nothing. The operator provisions a company, its first admin sets a password
/// from a link that works once and expires, the workspace sees only itself, the roles it adds land on their own
/// screens, a person is switched off and gets the refusal the product documents, and a deleted record comes back as
/// the row that left.
///
/// <para>Every test here provisions its own workspace through the operator's own door, so every row and every count it
/// asserts on is its own: no test in this class reads a person, a listing or an enquiry that another test wrote, and
/// the suite's shared workspace is never touched. The two halves that were already measured - an empty catalogue and
/// the per-role permission map - live in the step's own patch; what is measured here is the half that was named as
/// missing: the provisioning route with its one-time link, deactivating a person, and delete-and-restore.</para>
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class WorkspaceFromNothingTests
{
    private readonly ApiFactory _factory;

    public WorkspaceFromNothingTests(ApiFactory factory) => _factory = factory;

    private sealed record Provisioned(Guid WorkspaceId, string Slug, string AdminEmail, string AdminToken);

    private const string NewPassword = "Chosen!Pass1";

    /// <summary>
    /// The operator provisions the company, then the first admin's password is set from the link the mail carries.
    /// Nothing here invents a workspace or a password row: this is the door a real company comes in through.
    /// </summary>
    private async Task<Provisioned> ProvisionAsync(Api api, string tag)
    {
        var companyName = $"Provisioned {tag}";
        var adminEmail = $"admin-{tag}@provisioned.local";
        var response = await api.PostAsync("/api/platform/workspaces/provision",
            new { companyName, adminEmail }, _factory.OperatorToken);
        Assert.True(response.IsSuccessStatusCode, await response.TextAsync());
        var body = await response.BodyAsync();
        Assert.True(body.GetProperty("created").GetBoolean());
        var workspaceId = body.GetProperty("workspaceId").GetGuid();
        var slug = body.GetProperty("slug").GetString()!;

        var token = LinkTokenFor(adminEmail);
        var set = await api.PostAsync("/api/auth/password/set", new { token, newPassword = NewPassword });
        Assert.True(set.IsSuccessStatusCode, await set.TextAsync());

        var login = await api.PostAsync("/api/auth/login", new { email = adminEmail, password = NewPassword }, null, slug);
        Assert.True(login.IsSuccessStatusCode, await login.TextAsync());
        var adminToken = (await login.BodyAsync()).GetProperty("token").GetString()!;
        return new Provisioned(workspaceId, slug, adminEmail, adminToken);
    }

    /// <summary>
    /// The one-time token, read from the mail the sender actually wrote. The row holds only its hash, so the mail is
    /// the instrument: a test that read the hash would be proving a column, not the link a person clicks.
    /// </summary>
    private string LinkTokenFor(string address)
    {
        var file = Directory.GetFiles(_factory.OutboxPath, $"*{address}*")
            .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
        Assert.NotNull(file);
        var text = File.ReadAllText(file!);
        var match = Regex.Match(text, "/reset/([A-Za-z0-9_-]{20,})");
        Assert.True(match.Success, "the mail carried no set-password link");
        return match.Groups[1].Value;
    }

    private static async Task<Guid> CreatePersonAsync(Api api, Provisioned workspace, string role, string name)
    {
        var email = $"{role.ToLowerInvariant()}-{Guid.NewGuid():N}@{workspace.Slug}.local";
        var created = await api.PostAsync("/api/admin/users", new
        {
            email, fullName = name, password = ApiFactory.MemberPassword, role
        }, workspace.AdminToken, workspace.Slug);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        return (await created.BodyAsync()).GetProperty("id").GetGuid();
    }

    private static async Task<string> SignInAsync(Api api, Provisioned workspace, string email, string password)
    {
        var login = await api.PostAsync("/api/auth/login", new { email, password }, null, workspace.Slug);
        Assert.True(login.IsSuccessStatusCode, await login.TextAsync());
        return (await login.BodyAsync()).GetProperty("token").GetString()!;
    }

    private static async Task<Guid> CreatePropertyAsync(Api api, Provisioned workspace)
    {
        var created = await api.PostAsync("/api/admin/properties", new
        {
            title = $"A villa in {workspace.Slug}", description = "A villa", type = "villa", status = "available",
            price = 2_400_000m, currency = "EGP", bedrooms = 4, bathrooms = 3, areaSqm = 310.0,
            city = "Cairo", district = "New Cairo", isPublished = true, isFeatured = false,
            features = new[] { "Garden" }
        }, workspace.AdminToken, workspace.Slug);
        Assert.True(created.IsSuccessStatusCode, await created.TextAsync());
        return (await created.BodyAsync()).GetProperty("id").GetGuid();
    }

    /// <summary>The components the product says this person may see, from the map a client draws its navigation from.</summary>
    private static async Task<Dictionary<string, bool>> MapAsync(Api api, string token, string slug)
    {
        var body = await (await api.GetAsync("/api/permissions/me", token, slug)).BodyAsync();
        return body.GetProperty("routes").EnumerateArray()
            .Where(row => row.GetProperty("method").GetString() == "GET")
            .GroupBy(row => row.GetProperty("path").GetString()!)
            .ToDictionary(group => group.Key, group => group.First().GetProperty("allowed").GetBoolean());
    }

    [Fact]
    public async Task The_operator_provisions_a_company_and_its_link_opens_it_exactly_once()
    {
        using var api = new Api(_factory);
        var tag = Guid.NewGuid().ToString("N")[..8];
        var companyName = $"Provisioned {tag}";
        var adminEmail = $"admin-{tag}@provisioned.local";

        var provisioned = await api.PostAsync("/api/platform/workspaces/provision",
            new { companyName, adminEmail }, _factory.OperatorToken);
        Assert.Equal(HttpStatusCode.Created, provisioned.StatusCode);
        var body = await provisioned.BodyAsync();
        var workspaceId = body.GetProperty("workspaceId").GetGuid();
        var slug = body.GetProperty("slug").GetString()!;
        // The link is in the mail, so the answer says it was sent and carries no link of its own. No password travels.
        Assert.True(body.GetProperty("emailSent").GetBoolean());
        // Null values are left out of an answer, so "no link in the body" is the property being absent, not null.
        Assert.False(body.TryGetProperty("setPasswordUrl", out var link) && link.ValueKind != JsonValueKind.Null);
        var text = await provisioned.TextAsync();
        Assert.DoesNotContain("passwordHash", text, StringComparison.OrdinalIgnoreCase);

        // The admin exists in the new workspace and cannot sign in with anything yet: the random password was never told.
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var admin = await db.Users.IgnoreQueryFilters().FirstAsync(u => u.Email == adminEmail);
            Assert.Equal(workspaceId, admin.TenantId);
            var row = await db.PasswordResetTokens.IgnoreQueryFilters()
                .FirstOrDefaultAsync(t => t.UserId == admin.Id && t.CodeHash == null && t.UsedAt == null);
            Assert.NotNull(row);
            Assert.InRange(row!.ExpiresAt, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(31));
        }

        // The link works once: it sets the password, the person signs in, and the same link is spent.
        var token = LinkTokenFor(adminEmail);
        var set = await api.PostAsync("/api/auth/password/set", new { token, newPassword = NewPassword });
        Assert.Equal(HttpStatusCode.NoContent, set.StatusCode);
        var adminToken = await SignInAsync(api, new Provisioned(workspaceId, slug, adminEmail, string.Empty),
            adminEmail, NewPassword);
        var me = await (await api.GetAsync("/api/auth/me", adminToken, slug)).BodyAsync();
        Assert.Equal(workspaceId, me.GetProperty("tenant").GetProperty("id").GetGuid());

        var again = await api.PostAsync("/api/auth/password/set", new { token, newPassword = "Another!Pass2" });
        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);

        // An expired link is refused too, and the refusal names the link rather than the password: a person who waited
        // too long is told to ask for a new one, not that what they typed was wrong.
        var stale = await IssuedTokenAsync(workspaceId, adminEmail, TimeSpan.FromMinutes(-1));
        var expired = await api.PostAsync("/api/auth/password/set", new { token = stale, newPassword = "Another!Pass3" });
        Assert.Equal(HttpStatusCode.BadRequest, expired.StatusCode);
        // The sentence names the link, not the password. It carries no machine code today - the one refusal on this
        // route that does not - which is recorded as a finding in the ledger rather than asserted as if it did.
        Assert.Contains("not valid, or it has expired", await expired.TextAsync());
    }

    /// <summary>A fresh link of the same kind, aged past its own expiry, so the expiry rule is measured rather than read.</summary>
    private async Task<string> IssuedTokenAsync(Guid tenantId, string email, TimeSpan lifetime)
    {
        var raw = Enhance.Api.Features.Auth.OneTimeSecret.NewToken();
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = await db.Users.IgnoreQueryFilters().FirstAsync(u => u.Email == email);
        db.PasswordResetTokens.Add(new PasswordResetToken
        {
            TenantId = tenantId,
            UserId = user.Id,
            TokenHash = Enhance.Api.Features.Auth.OneTimeSecret.Hash(raw),
            CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-40),
            ExpiresAt = DateTimeOffset.UtcNow + lifetime
        });
        await db.SaveChangesAsync();
        return raw;
    }

    [Fact]
    public async Task The_new_workspace_sees_only_itself_and_each_role_lands_on_its_own_screens()
    {
        using var api = new Api(_factory);
        var tag = Guid.NewGuid().ToString("N")[..8];
        var workspace = await ProvisionAsync(api, tag);

        // Its own catalogue is its own: nothing from the suite's first workspace is in it.
        var properties = await (await api.GetAsync("/api/admin/properties", workspace.AdminToken, workspace.Slug)).BodyAsync();
        Assert.Equal(0, properties.GetProperty("total").GetInt32());
        var users = await (await api.GetAsync("/api/admin/users", workspace.AdminToken, workspace.Slug)).BodyAsync();
        Assert.Equal(1, users.GetProperty("total").GetInt32());

        // Another workspace's unit is not found by its id, on this workspace's address and token.
        var resources = await _factory.ResourcesAsync();
        var foreign = await api.GetAsync($"/api/admin/properties/{resources.AlphaPropertyId}", workspace.AdminToken, workspace.Slug);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);

        // The four roles it adds, each signed in on its own account, checked against the product's own route map and
        // then by calling the route: a map is a claim, and the call is the answer.
        await CreatePersonAsync(api, workspace, "Manager", "Manager Person");
        await CreatePersonAsync(api, workspace, "Sales", "Sales Person");
        await CreatePersonAsync(api, workspace, "Editor", "Editor Person");

        var salesEmail = await EmailOfAsync(workspace, "Sales");
        var editorEmail = await EmailOfAsync(workspace, "Editor");
        var salesToken = await SignInAsync(api, workspace, salesEmail, ApiFactory.MemberPassword);
        var editorToken = await SignInAsync(api, workspace, editorEmail, ApiFactory.MemberPassword);

        var editorMap = await MapAsync(api, editorToken, workspace.Slug);
        var salesMap = await MapAsync(api, salesToken, workspace.Slug);
        Assert.False(editorMap["/api/admin/leads"]);
        Assert.True(salesMap["/api/admin/leads"]);
        Assert.False(salesMap["/api/admin/reports"]);

        var editorLeads = await api.GetAsync("/api/admin/leads", editorToken, workspace.Slug);
        Assert.Equal(HttpStatusCode.Forbidden, editorLeads.StatusCode);
        var salesLeads = await api.GetAsync("/api/admin/leads", salesToken, workspace.Slug);
        Assert.True(salesLeads.IsSuccessStatusCode, await salesLeads.TextAsync());

        // And none of them is in the workspace it was not added to: a token asked for on another workspace's address
        // answers with its own workspace, because the host is not what decides a signed-in request.
        var foreignMe = await (await api.GetAsync("/api/auth/me", salesToken, ApiFactory.AlphaSlug)).BodyAsync();
        Assert.Equal(workspace.WorkspaceId, foreignMe.GetProperty("tenant").GetProperty("id").GetGuid());
    }

    private async Task<string> EmailOfAsync(Provisioned workspace, string role)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Users.IgnoreQueryFilters()
            .Where(u => u.TenantId == workspace.WorkspaceId && u.FullName == role + " Person")
            .Select(u => u.Email!)
            .FirstAsync();
    }

    [Fact]
    public async Task A_switched_off_person_is_refused_by_the_sentence_the_product_documents()
    {
        using var api = new Api(_factory);
        var tag = Guid.NewGuid().ToString("N")[..8];
        var workspace = await ProvisionAsync(api, tag);

        var salesId = await CreatePersonAsync(api, workspace, "Sales", "Sales Person");
        var salesEmail = await EmailOfAsync(workspace, "Sales");
        var salesToken = await SignInAsync(api, workspace, salesEmail, ApiFactory.MemberPassword);

        // The owner cannot be switched off: there is nobody above them in the workspace to switch them back on.
        var owner = await (await api.GetAsync("/api/auth/me", workspace.AdminToken, workspace.Slug)).BodyAsync();
        var ownerId = owner.GetProperty("id").GetGuid();
        var ownerOff = await api.PatchAsync($"/api/admin/users/{ownerId}/active", new { isActive = false },
            workspace.AdminToken, workspace.Slug);
        Assert.Equal(HttpStatusCode.BadRequest, ownerOff.StatusCode);
        Assert.Contains("workspace owner cannot be deactivated", await ownerOff.TextAsync());

        // An enquiry nobody has handed over yet keeps the person on: the refusal says how many and where to hand them
        // over, so the admin finishes the job in one action instead of hunting the board for what they lost.
        await CreatePropertyAsync(api, workspace);
        var enquiry = await api.PostAsync("/api/leads", new
        {
            name = "Visitor", email = $"visitor-{tag}@outside.local", message = "Is it still available?"
        }, null, workspace.Slug);
        Assert.True(enquiry.IsSuccessStatusCode, await enquiry.TextAsync());
        var leadId = (await enquiry.BodyAsync()).GetProperty("id").GetGuid();
        var assigned = await api.PutAsync($"/api/admin/leads/{leadId}/owner", new { ownerId = salesId },
            workspace.AdminToken, workspace.Slug);
        Assert.True(assigned.IsSuccessStatusCode, await assigned.TextAsync());

        var blocked = await api.PatchAsync($"/api/admin/users/{salesId}/active", new { isActive = false },
            workspace.AdminToken, workspace.Slug);
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        var blockedBody = await blocked.BodyAsync();
        Assert.Equal(1, blockedBody.GetProperty("openLeads").GetInt32());
        Assert.Equal($"/api/admin/users/{salesId}/handover", blockedBody.GetProperty("handoverUrl").GetString());

        // The handover moves the enquiry by the routing rule, and then the same switch is accepted.
        var handover = await api.PostAsync($"/api/admin/users/{salesId}/handover", null, workspace.AdminToken, workspace.Slug);
        Assert.True(handover.IsSuccessStatusCode, await handover.TextAsync());
        Assert.Equal(1, (await handover.BodyAsync()).GetProperty("moved").GetInt32());

        var off = await api.PatchAsync($"/api/admin/users/{salesId}/active", new { isActive = false },
            workspace.AdminToken, workspace.Slug);
        Assert.Equal(HttpStatusCode.NoContent, off.StatusCode);

        // Signing in is refused with the documented sentence and its code.
        var login = await api.PostAsync("/api/auth/login",
            new { email = salesEmail, password = ApiFactory.MemberPassword }, null, workspace.Slug);
        Assert.Equal(HttpStatusCode.Forbidden, login.StatusCode);
        var loginBody = await login.BodyAsync();
        Assert.Equal("auth.account_disabled", loginBody.GetProperty("errorCode").GetString());
        Assert.Contains("This account is disabled.", loginBody.GetProperty("detail").GetString());

        // And the token already in their hand stops working at once, with the sentence that says why.
        var held = await api.GetAsync("/api/admin/leads", salesToken, workspace.Slug);
        Assert.Equal(HttpStatusCode.Unauthorized, held.StatusCode);
        // The sentence is carried where a bearer challenge carries it, so a client reads it rather than a bare
        // invalid_token: the body of a 401 is empty by design.
        var challenge = string.Join(" ", held.Headers.WwwAuthenticate.Select(h => h.ToString()));
        Assert.Contains("no longer active", challenge);

        // Switching them back on puts both back: the sign-in and the sentence are the product's, not a one-way door.
        var back = await api.PatchAsync($"/api/admin/users/{salesId}/active", new { isActive = true },
            workspace.AdminToken, workspace.Slug);
        Assert.Equal(HttpStatusCode.NoContent, back.StatusCode);
        var signedInAgain = await SignInAsync(api, workspace, salesEmail, ApiFactory.MemberPassword);
        Assert.False(string.IsNullOrWhiteSpace(signedInAgain));
    }

    [Fact]
    public async Task A_deleted_record_comes_back_as_exactly_the_row_that_left()
    {
        using var api = new Api(_factory);
        var tag = Guid.NewGuid().ToString("N")[..8];
        var workspace = await ProvisionAsync(api, tag);

        var propertyId = await CreatePropertyAsync(api, workspace);
        var before = await (await api.GetAsync($"/api/admin/properties/{propertyId}", workspace.AdminToken, workspace.Slug)).BodyAsync();
        var title = before.GetProperty("title").GetString();
        var slug = before.GetProperty("slug").GetString();
        var price = before.GetProperty("price").GetDecimal();

        var deleted = await api.DeleteAsync($"/api/admin/properties/{propertyId}", workspace.AdminToken, workspace.Slug);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        var gone = await api.GetAsync($"/api/admin/properties/{propertyId}", workspace.AdminToken, workspace.Slug);
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);

        // It is in the bin, with who removed it, and it is the only row of its kind in this workspace's bin.
        var bin = await (await api.GetAsync("/api/admin/deleted", workspace.AdminToken, workspace.Slug)).BodyAsync();
        var row = bin.EnumerateArray().Single(r => r.GetProperty("id").GetGuid() == propertyId);
        Assert.Equal("property", row.GetProperty("kind").GetString());
        Assert.False(string.IsNullOrWhiteSpace(row.GetProperty("deletedBy").GetString()));

        // Another workspace cannot restore it, and does not see it: the boundary holds on the one write that reads
        // past the deleted marker.
        var foreignRestore = await api.PostAsync($"/api/admin/deleted/property/{propertyId}/restore", null,
            _factory.OperatorToken, ApiFactory.AlphaSlug);
        Assert.Equal(HttpStatusCode.NotFound, foreignRestore.StatusCode);
        var foreignBin = await (await api.GetAsync("/api/admin/deleted", _factory.OperatorToken, ApiFactory.AlphaSlug)).BodyAsync();
        Assert.DoesNotContain(foreignBin.EnumerateArray(), r => r.GetProperty("id").GetGuid() == propertyId);

        var restored = await api.PostAsync($"/api/admin/deleted/property/{propertyId}/restore", null,
            workspace.AdminToken, workspace.Slug);
        Assert.True(restored.IsSuccessStatusCode, await restored.TextAsync());
        Assert.True((await restored.BodyAsync()).GetProperty("restored").GetBoolean());

        // Exactly the row that left: same id, same title, same price, and the slug it had rather than the freed one.
        var after = await (await api.GetAsync($"/api/admin/properties/{propertyId}", workspace.AdminToken, workspace.Slug)).BodyAsync();
        Assert.Equal(title, after.GetProperty("title").GetString());
        Assert.Equal(price, after.GetProperty("price").GetDecimal());
        Assert.Equal(slug, after.GetProperty("slug").GetString());
        var binAfter = await (await api.GetAsync("/api/admin/deleted", workspace.AdminToken, workspace.Slug)).BodyAsync();
        Assert.DoesNotContain(binAfter.EnumerateArray(), r => r.GetProperty("id").GetGuid() == propertyId);

        // Restoring a row that is not deleted is refused rather than silently rewriting it.
        var twice = await api.PostAsync($"/api/admin/deleted/property/{propertyId}/restore", null,
            workspace.AdminToken, workspace.Slug);
        Assert.Equal(HttpStatusCode.Conflict, twice.StatusCode);

        // The catalogue is exactly one row again: the restore did not leave a copy behind.
        var list = await (await api.GetAsync("/api/admin/properties", workspace.AdminToken, workspace.Slug)).BodyAsync();
        Assert.Equal(1, list.GetProperty("total").GetInt32());
    }
}
