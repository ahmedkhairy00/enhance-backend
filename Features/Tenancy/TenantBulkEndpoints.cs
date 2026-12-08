using Enhance.Api.Common;
using Enhance.Api.Data;

namespace Enhance.Api.Features.Tenancy;

public sealed record BulkWorkspaceRequest(IReadOnlyList<WorkspaceRow>? Companies, string? DefaultPassword, bool? DryRun);

/// <summary>
/// Creates many workspaces in one call, from a JSON list or from the CSV a spreadsheet exports. Each row comes
/// back with its own outcome, so one bad line does not hide the two hundred that worked.
///
/// An admin of a workspace can run this, which is the same power anonymous signup already has on this site:
/// a workspace is a trial that costs nothing until a card is added. It is not a platform console, and there is
/// no cross-workspace billing behind it.
/// </summary>
public static class TenantBulkEndpoints
{
    public static IEndpointRouteBuilder MapTenantBulkEndpoints(this IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup("/admin/tenants").RequireAuthorization("Admin").WithTags("Admin: Workspaces");

        admin.MapPost("/bulk", async (BulkWorkspaceRequest request, WorkspaceFactory factory, CancellationToken ct) =>
        {
            var rows = request.Companies ?? Array.Empty<WorkspaceRow>();
            if (rows.Count == 0) return ApiResults.BadRequest("Send at least one company.");
            if (rows.Count > WorkspaceFactory.MaxPerRequest)
                return ApiResults.BadRequest($"Send at most {WorkspaceFactory.MaxPerRequest} companies per call, in two batches if you have more.");

            var result = await factory.CreateAsync(rows, request.DefaultPassword, request.DryRun ?? false, ct);
            return Results.Ok(result);
        })
        .WithName("BulkCreateWorkspaces");

        admin.MapPost("/bulk/csv", async (HttpRequest http, WorkspaceFactory factory, CancellationToken ct, string? defaultPassword = null, bool dryRun = false) =>
        {
            using var reader = new StreamReader(http.Body);
            var text = await reader.ReadToEndAsync(ct);
            var rows = WorkspaceFactory.ParseCsv(text);
            if (rows.Count == 0) return ApiResults.BadRequest("No rows found. Each line is company, owner name, email, password, plan.");
            if (rows.Count > WorkspaceFactory.MaxPerRequest)
                return ApiResults.BadRequest($"That file holds {rows.Count} companies. Send at most {WorkspaceFactory.MaxPerRequest} at a time.");

            var result = await factory.CreateAsync(rows, defaultPassword, dryRun, ct);
            return Results.Ok(result);
        })
        .WithName("BulkCreateWorkspacesFromCsv");


        return app;
    }
}
