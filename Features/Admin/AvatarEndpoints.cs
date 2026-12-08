using Enhance.Api.Common;
using Enhance.Api.Data;
using Enhance.Api.Infrastructure.Media;
using Enhance.Api.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;

namespace Enhance.Api.Features.Admin;

public static class AvatarEndpoints
{
    public static IEndpointRouteBuilder MapAvatarEndpoints(this IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup("/admin/users").WithTags("Admin: Users").RequireAuthorization("Admin");

        // A photo for a team member. It is validated by content, cropped square and stored as WebP.
        admin.MapPost("/{id:guid}/avatar", async (Guid id, HttpContext http, AppDbContext db,
            IStorageService storage, ImagePipeline images, CancellationToken ct) =>
        {
            if (!http.Request.HasFormContentType) return ApiResults.BadRequest("Send the photo as multipart/form-data in the field 'file'.");
            var form = await http.Request.ReadFormAsync(ct);
            var file = form.Files.GetFile("file");
            if (file is null || file.Length == 0) return ApiResults.BadRequest("A photo is required.");
            if (file.Length > 8 * 1024 * 1024) return ApiResults.BadRequest("The photo must be smaller than 8 MB.");

            var user = await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct);
            if (user is null) return ApiResults.NotFound("That person is not in this workspace.");

            await using var stream = file.OpenReadStream();
            var typeError = await FileTypeValidator.ValidateAsync(stream, file.ContentType ?? string.Empty, ct);
            if (typeError is not null) return ApiResults.BadRequest(typeError);
            stream.Position = 0;

            var processed = await images.ProcessAsync(stream, ct);
            var smallest = processed.Variants.OrderBy(v => v.Width).First();
            await using var avatarStream = new MemoryStream(smallest.Bytes);
            var key = $"avatars/{user.Id}/{Guid.NewGuid():N}.webp";
            await storage.SaveAsync(avatarStream, key, "image/webp", ct);

            user.AvatarUrl = storage.PublicUrl(key);
            await db.SaveChangesAsync(ct);

            return Results.Ok(new { user.Id, avatarUrl = user.AvatarUrl });
        })
        .WithName("UploadAvatar");

        return app;
    }
}
