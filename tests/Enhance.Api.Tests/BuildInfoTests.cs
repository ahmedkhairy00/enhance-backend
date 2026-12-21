using System.Globalization;
using System.Net;
using System.Text.Json;
using Enhance.Api.Infrastructure;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// The route that answers "which build is this host running?". It exists because every backend merge could only be
/// reported as "in main but not provable as live": nothing outside the host could tell one build from another.
///
/// The tests hold the two things that makes it worth having - the answer comes from the assembly that is running
/// rather than from the clock at request time, and the answer carries the three publishable facts and nothing that
/// describes the deployment.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class BuildInfoTests
{
    private readonly ApiFactory _factory;

    public BuildInfoTests(ApiFactory factory) => _factory = factory;

    [Fact]
    public async Task Anyone_can_read_which_build_is_running()
    {
        using var api = new Api(_factory);
        var response = await api.GetAsync("/api/build");
        var text = await response.TextAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(text);
        var body = document.RootElement;

        // The commit is the build's own sha, or null when the build could not read one. It is never a message from a
        // command that failed, which is what a host without git on its PATH used to publish here.
        var commit = body.GetProperty("commit").GetString();
        Assert.True(commit is null || (commit.Length == 40 && commit.All(Uri.IsHexDigit)),
            $"commit is neither a 40-character sha nor null: {commit}");

        Assert.Equal(BuildInfo.Version, body.GetProperty("version").GetString());
        Assert.False(string.IsNullOrWhiteSpace(BuildInfo.Version));

        // The build time is a real UTC instant, and it is not in the future: a stamp that reads later than now is a
        // stamp from the wrong clock, which would make "is this build newer than the one I merged?" unanswerable.
        var built = body.GetProperty("builtAtUtc").GetString();
        if (built is not null)
        {
            Assert.True(DateTimeOffset.TryParse(built, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal,
                    out var builtAt), $"builtAtUtc is not a timestamp: {built}");
            Assert.True(builtAt <= DateTimeOffset.UtcNow.AddMinutes(1), $"builtAtUtc is in the future: {built}");
        }
    }

    [Fact]
    public void A_commit_is_a_sha_and_a_failed_command_is_not_one()
    {
        // What the host's build machine actually stamped when git was not on its PATH. Publishing it made the route
        // that exists to answer "which build is live?" answer with the shell's complaint instead.
        const string complaint = "'git' is not recognized as an internal or external command,\noperable program or batch file.";
        Assert.Null(BuildInfo.CommitFrom(complaint));
        Assert.Null(BuildInfo.CommitFrom(""));
        Assert.Null(BuildInfo.CommitFrom(null));
        Assert.Null(BuildInfo.CommitFrom("main"));

        const string sha = "0bfe97624bfcf9baeb49b9ec800ee834b0755f1d";
        Assert.Equal(sha, BuildInfo.CommitFrom(sha));
        Assert.Equal(sha, BuildInfo.CommitFrom($"  {sha}\n"));
    }

    [Fact]
    public async Task The_answer_comes_from_the_assembly_and_not_from_the_moment_it_is_asked()
    {
        using var api = new Api(_factory);
        var first = await (await api.GetAsync("/api/build")).BodyAsync();
        await Task.Delay(1100);
        var second = await (await api.GetAsync("/api/build")).BodyAsync();

        // Two requests a second apart answer with the same build. A time computed while answering would move.
        Assert.Equal(first.GetProperty("builtAtUtc").GetString(), second.GetProperty("builtAtUtc").GetString());
        Assert.Equal(first.GetProperty("commit").GetString(), second.GetProperty("commit").GetString());
    }

    [Fact]
    public async Task Nothing_but_the_three_publishable_facts_is_published()
    {
        using var api = new Api(_factory);
        var body = await (await api.GetAsync("/api/build")).BodyAsync();

        var published = body.EnumerateObject().Select(property => property.Name).OrderBy(name => name).ToArray();
        Assert.Equal(new[] { "builtAtUtc", "commit", "version" }, published);
    }

    [Fact]
    public async Task The_answer_is_never_stored()
    {
        using var api = new Api(_factory);
        var response = await api.GetAsync("/api/build");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.TryGetValues("Cache-Control", out var values), "no Cache-Control on the build answer");
        Assert.Contains("no-store", values!);
    }
}
