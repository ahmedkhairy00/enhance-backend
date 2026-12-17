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

        // The commit is the build's own, or the word the build writes when it had no repository to read one from.
        var commit = body.GetProperty("commit").GetString();
        Assert.True(commit == BuildInfo.Unknown || (commit!.Length == 40 && commit.All(Uri.IsHexDigit)),
            $"commit is neither a 40-character sha nor \"unknown\": {commit}");

        Assert.Equal(BuildInfo.Version, body.GetProperty("version").GetString());
        Assert.False(string.IsNullOrWhiteSpace(BuildInfo.Version));

        // The build time is a real UTC instant, and it is not in the future: a stamp that reads later than now is a
        // stamp from the wrong clock, which would make "is this build newer than the one I merged?" unanswerable.
        var built = body.GetProperty("builtAtUtc").GetString();
        if (built != BuildInfo.Unknown)
        {
            Assert.True(DateTimeOffset.TryParse(built, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal,
                    out var builtAt), $"builtAtUtc is not a timestamp: {built}");
            Assert.True(builtAt <= DateTimeOffset.UtcNow.AddMinutes(1), $"builtAtUtc is in the future: {built}");
        }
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
