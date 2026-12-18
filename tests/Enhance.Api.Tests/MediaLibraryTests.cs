using System.Net;
using Enhance.Api.Data;
using Enhance.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Enhance.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class MediaLibraryTests
{
    private readonly ApiFactory _factory;

    public MediaLibraryTests(ApiFactory factory) => _factory = factory;

    [Fact]
    public async Task The_library_listing_returns_failed_assets_so_they_can_be_removed()
    {
        var id = Guid.NewGuid();
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.MediaAssets.Add(new MediaAsset
            {
                Id = id,
                TenantId = _factory.AlphaTenantId,
                Kind = MediaKind.Image,
                Status = MediaStatus.Failed,
                StorageKey = $"projects/test/{id:N}/original.webp",
                OriginalFileName = "failed-upload.webp",
                ContentType = "image/webp",
                Error = "Image processing failed"
            });
            await db.SaveChangesAsync();
        }

        try
        {
            using var api = new Api(_factory);
            var listed = await api.GetAsync("/api/admin/media?pageSize=100", _factory.ManagerToken, ApiFactory.AlphaSlug);
            Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
            var body = await listed.BodyAsync();
            var failed = body.GetProperty("items").EnumerateArray()
                .Single(item => item.GetProperty("id").GetGuid() == id);
            Assert.Equal("failed", failed.GetProperty("status").GetString());

            var deleted = await api.DeleteAsync($"/api/admin/media/{id}", _factory.ManagerToken, ApiFactory.AlphaSlug);
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        }
        finally
        {
            using var scope = _factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.MediaAssets.IgnoreQueryFilters().Where(asset => asset.Id == id).ExecuteDeleteAsync();
        }
    }
}
