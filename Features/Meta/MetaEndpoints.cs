using Enhance.Api.Domain.Validation;

namespace Enhance.Api.Features.Meta;

public static class MetaEndpoints
{
    public static IEndpointRouteBuilder MapMetaEndpoints(this IEndpointRouteBuilder app)
    {
        // The rules the server enforces, published so the frontend cannot drift from them.
        app.MapGet("/meta/validation", () => Results.Ok(RuleSet.Describe()))
            .AllowAnonymous()
            .WithName("ValidationRules");
        return app;
    }
}
