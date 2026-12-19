using System.Text.Json;
using Enhance.Api.Data;
using Enhance.Api.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Enhance.Api.Tests;

/// <summary>
/// Taking the photo off an account, through the route the account screen calls.
///
/// Clearing it is not the same as replacing it: the address on the person is emptied so every screen falls back to
/// their initials, and the file behind it stays where it is. A picture that has already been sent in a mail or is
/// still in a cache is not safe to delete the moment somebody asks, and a file nothing points at costs almost
/// nothing. A second press is the same answer as the first, because a screen that was slow is not an error.
///
/// It works on the manager the suite already has rather than adding a person: a workspace sells seats, and a test
/// that needs somebody to be somebody should not spend one.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class AvatarRemovalTests
{
    private readonly ApiFactory _factory;

    public AvatarRemovalTests(ApiFactory factory) => _factory = factory;

    [Fact]
    public async Task Taking_the_photo_off_clears_the_address_and_keeps_the_file()
    {
        using var api = new Api(_factory);
        var me = await MeAsync(api);

        // A picture the person is wearing: the address is on the row and the bytes are in the store.
        var key = $"avatars/{me:N}/{Guid.NewGuid():N}.webp";
        string address;
        using (var scope = _factory.Services.CreateScope())
        {
            var storage = scope.ServiceProvider.GetRequiredService<IStorageService>();
            await using (var bytes = new MemoryStream(new byte[] { 82, 73, 70, 70, 1, 2, 3, 4 }))
                await storage.SaveAsync(bytes, key, "image/webp");
            address = storage.PublicUrl(key);
        }

        await WearingAsync(me, address);
        Assert.Equal(address, (await (await api.GetAsync("/api/auth/me", _factory.ManagerToken)).BodyAsync())
            .GetProperty("avatarUrl").GetString());

        var removed = await api.DeleteAsync("/api/me/avatar", _factory.ManagerToken);
        Assert.True(removed.IsSuccessStatusCode, await removed.TextAsync());
        // The API leaves a null out of its answers, the way it does for every other field it clears.
        AssertNoPhotoNamed(await removed.BodyAsync(), "the answer still names a photo");

        // Every screen reads the person back, so the answer is the session rather than only the row.
        AssertNoPhotoNamed(await (await api.GetAsync("/api/auth/me", _factory.ManagerToken)).BodyAsync(),
            "the session still wears the photo");
        Assert.Null(await WithDbAsync(db => db.Users.IgnoreQueryFilters().Where(u => u.Id == me)
            .Select(u => u.AvatarUrl).FirstAsync()));

        // Clearing the address is not deleting the file: the bytes are still in the store where the old address
        // pointed, which is what makes a picture already in a mail or in a cache safe to have removed.
        using (var scope = _factory.Services.CreateScope())
        {
            var storage = scope.ServiceProvider.GetRequiredService<IStorageService>();
            Assert.NotNull(await storage.ReadAsync(key));
        }
    }

    [Fact]
    public async Task A_second_press_is_the_same_answer_as_the_first()
    {
        using var api = new Api(_factory);
        var me = await MeAsync(api);
        await WearingAsync(me, $"/media/avatars/{me:N}/wearing.webp");

        Assert.True((await api.DeleteAsync("/api/me/avatar", _factory.ManagerToken)).IsSuccessStatusCode);

        // Nobody has a photo on this account any more, and asking again is not an error to show anybody.
        var again = await api.DeleteAsync("/api/me/avatar", _factory.ManagerToken);
        Assert.True(again.IsSuccessStatusCode, await again.TextAsync());
        AssertNoPhotoNamed(await again.BodyAsync(), "the answer still names a photo");
        Assert.Null(await WithDbAsync(db => db.Users.IgnoreQueryFilters().Where(u => u.Id == me)
            .Select(u => u.AvatarUrl).FirstAsync()));
    }

    private async Task<Guid> MeAsync(Api api)
    {
        var response = await api.GetAsync("/api/auth/me", _factory.ManagerToken);
        Assert.True(response.IsSuccessStatusCode, await response.TextAsync());
        return (await response.BodyAsync()).GetProperty("id").GetGuid();
    }

    /// <summary>Puts an address on the person, the way an upload leaves one behind.</summary>
    private Task<Guid> WearingAsync(Guid userId, string address) => WithDbAsync(async db =>
    {
        var user = await db.Users.IgnoreQueryFilters().FirstAsync(u => u.Id == userId);
        user.AvatarUrl = address;
        await db.SaveChangesAsync();
        return user.Id;
    });

    /// <summary>The field is absent or null: the API does not send a null, so either shape means "no photo".</summary>
    private static void AssertNoPhotoNamed(JsonElement body, string because) =>
        Assert.True(!body.TryGetProperty("avatarUrl", out var named) || named.ValueKind == JsonValueKind.Null, because);

    private async Task<T> WithDbAsync<T>(Func<AppDbContext, Task<T>> action)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await action(db);
    }
}
