using Enhance.Api.Infrastructure;

namespace Enhance.Api.Features.Build;

/// <summary>
/// The one anonymous route that answers "which build is this host running?".
///
/// Every backend change that merged sat in <c>main</c> unprovable from outside: nothing short of signing in told one
/// build from another, so "in main but not provable as live" was the only sentence a merge could produce, and whether
/// the host had been published at all was a question for the person who publishes. Three facts answer it in one
/// request, and all three are safe to publish: the commit, the assembly version and the build time.
///
/// What is deliberately absent is everything that would describe the deployment rather than the build - no
/// configuration values, no connection strings, no host paths, no environment names.
/// </summary>
public static class BuildInfoEndpoints
{
    public static IEndpointRouteBuilder MapBuildInfoEndpoints(this IEndpointRouteBuilder app)
    {
        // The token is taken for uniformity; BuildInfo is a static answer, so nothing here can be cancelled.
        app.MapGet("/build", (HttpContext http, CancellationToken _) =>
            {
                // An answer to "which build is live" is worthless if a proxy or a browser keeps it: the question is
                // asked precisely because the answer was supposed to change. This one route is never stored.
                http.Response.Headers.CacheControl = "no-store";
                return Results.Ok(new BuildResponse(BuildInfo.Commit, BuildInfo.Version, BuildInfo.BuiltAtUtc));
            })
            .AllowAnonymous()
            .WithName("BuildInfo");
        return app;
    }

    /// <summary>
    /// Three facts about the build and nothing else. A null <paramref name="Commit"/> or
    /// <paramref name="BuiltAtUtc"/> means the build could not write that fact down, which is said plainly rather than
    /// filled in with a guess - and rather than with whatever a failed command printed.
    /// </summary>
    public sealed record BuildResponse(string? Commit, string Version, string? BuiltAtUtc);
}
