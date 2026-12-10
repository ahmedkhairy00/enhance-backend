using System.Net;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Enhance.Api.Features.Tenancy;
using Enhance.Api.Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The platform's own front page exists on a fresh database because the seeder writes it, and the seeder never runs
/// again once a workspace has site settings - which every deployed database does. This pass is what puts the page
/// into a database built before the page existed. Two things have to hold: it creates the page when it is absent, and
/// it never edits a page that is already there, because the words on it may be the owner's.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class PlatformPageTests
{
    private readonly ApiFactory _factory;

    public PlatformPageTests(ApiFactory factory) => _factory = factory;

    private async Task<bool> RunPassAsync()
    {
        using var scope = _factory.Services.CreateScope();
        return await PlatformPageEnsure.RunAsync(
            scope.ServiceProvider.GetRequiredService<AppDbContext>(),
            scope.ServiceProvider.GetRequiredService<ITenantContext>(),
            _factory.Services.GetRequiredService<IConfiguration>(),
            NullLogger.Instance);
    }

    private async Task RemovePageAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var page = await db.SitePages.Include(p => p.Sections).ThenInclude(s => s.Items)
            .FirstOrDefaultAsync(p => p.Slug == PlatformCopy.PageSlug);
        if (page is null) return;

        var keys = page.Sections.Select(s => s.Id.ToString())
            .Concat(page.Sections.SelectMany(s => s.Items.Select(i => i.Id.ToString()))).ToList();
        db.Translations.RemoveRange(db.Translations.Where(t => keys.Contains(t.EntityKey)));
        db.SectionItems.RemoveRange(page.Sections.SelectMany(s => s.Items));
        db.SiteSections.RemoveRange(page.Sections);
        db.SitePages.Remove(page);
        await db.SaveChangesAsync();
    }

    private async Task<string?> HeroTitleAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.SiteSections.Where(s => s.Key == "hero" && s.Page!.Slug == PlatformCopy.PageSlug)
            .Select(s => s.Title).FirstOrDefaultAsync();
    }

    [Fact]
    public async Task The_page_is_created_when_absent_and_a_page_that_is_there_is_never_edited()
    {
        // The seeder wrote it on a fresh database, so the first run has nothing to do.
        Assert.False(await RunPassAsync());
        Assert.Equal("The place your brokerage works from.", await HeroTitleAsync());

        // A database seeded before the page existed: absent, and the API answers 404 for it.
        await RemovePageAsync();
        using (var api = new Api(_factory))
        {
            var missing = await api.GetAsync("/api/content/pages/platform", slug: ApiFactory.AlphaSlug);
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }

        // The pass puts it back, with the words from the table, in the default language and the four others.
        Assert.True(await RunPassAsync());
        Assert.Equal("The place your brokerage works from.", await HeroTitleAsync());

        using (var api = new Api(_factory))
        {
            var german = await api.GetAsync("/api/content/pages/platform?lang=de", slug: ApiFactory.AlphaSlug);
            Assert.Equal(HttpStatusCode.OK, german.StatusCode);
            var sections = (await german.BodyAsync()).GetProperty("sections").EnumerateArray().ToList();
            Assert.Equal("Der Ort, von dem aus Ihre Maklerfirma arbeitet.",
                sections.Single(s => s.GetProperty("key").GetString() == "hero").GetProperty("title").GetString());
            Assert.Equal(8, sections.Count);
        }

        // A second run writes nothing.
        Assert.False(await RunPassAsync());

        // And the workspace's own words survive a later run: the pass creates, it never refreshes.
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var hero = await db.SiteSections.FirstAsync(s => s.Key == "hero" && s.Page!.Slug == PlatformCopy.PageSlug);
            hero.Title = "Words this brokerage wrote itself";
            await db.SaveChangesAsync();
        }

        Assert.False(await RunPassAsync());
        Assert.Equal("Words this brokerage wrote itself", await HeroTitleAsync());
    }

    [Fact]
    public async Task The_pass_only_touches_the_platform_own_workspace()
    {
        // Beta is a customer workspace: it has no platform page and the pass must not give it one, because the page
        // is the platform's own front page and a customer's site is their own words.
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var beta = await db.Tenants.AsNoTracking().FirstAsync(t => t.Slug == ApiFactory.BetaSlug);
            scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(beta);
            Assert.False(await db.SitePages.AnyAsync(p => p.Slug == PlatformCopy.PageSlug));
        }

        await RunPassAsync();

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var beta = await db.Tenants.AsNoTracking().FirstAsync(t => t.Slug == ApiFactory.BetaSlug);
            scope.ServiceProvider.GetRequiredService<ITenantContext>().Set(beta);
            Assert.False(await db.SitePages.AnyAsync(p => p.Slug == PlatformCopy.PageSlug));
        }
    }

    [Fact]
    public async Task The_pass_warns_loudly_when_no_active_workspace_has_the_configured_slug()
    {
        // The failure this catches is the quiet one: Tenancy:DefaultSlug names a workspace the host does not serve,
        // so the page is never written, the route answers 404 and - at a production log level - nothing says so.
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var log = new CapturingLogger();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Tenancy:DefaultSlug"] = "no-workspace-has-this-slug"
        }).Build();

        Assert.False(await PlatformPageEnsure.RunAsync(db,
            scope.ServiceProvider.GetRequiredService<ITenantContext>(), config, log));

        var warning = Assert.Single(log.Entries, e => e.Level == LogLevel.Warning).Message;
        Assert.Contains("no-workspace-has-this-slug", warning);
        // The slugs that do exist are part of the message, because that is what shows the two disagreeing.
        Assert.Contains(ApiFactory.AlphaSlug, warning);
    }

    private sealed class CapturingLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = new();

        public IDisposable BeginScope<TState>(TState state) where TState : notnull => new NoScope();

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Entries.Add((logLevel, formatter(state, exception)));

        private sealed class NoScope : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }
}
