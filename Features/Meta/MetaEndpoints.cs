using Enhance.Api.Domain.Validation;

namespace Enhance.Api.Features.Meta;

public static class MetaEndpoints
{
    public static IEndpointRouteBuilder MapMetaEndpoints(this IEndpointRouteBuilder app)
    {
        // The rules the server enforces, published so the frontend cannot drift from them.
        // The token is taken for uniformity with every other endpoint; the answer is a static description of the rules, so
        // there is no work here for it to cancel.
        app.MapGet("/meta/validation", (CancellationToken _) => Results.Ok(RuleSet.Describe()))
            .AllowAnonymous()
            .WithName("ValidationRules");
        return app;
    }
}
