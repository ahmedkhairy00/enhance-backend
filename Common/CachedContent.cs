using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Enhance.Api.Common;

/// <summary>
/// A content answer a browser may keep. The payload is serialised here rather than by Results.Ok so the response can
/// carry an ETag over exactly the bytes it sends: a repeat visit revalidates in one small request and gets a 304
/// instead of the document again. The options are the application's own, so the shape is unchanged.
///
/// The hash is over the serialised body, which is why it moves with everything the body depends on - the language it
/// was asked for and the workspace it was read in, without either having to be named in the tag. Two visitors reading
/// different languages of the same address get different tags, and a revalidation can only match the answer it
/// actually holds.
///
/// The lifetime is deliberately short. He edits landing content in the console and publishes by hand, so a long
/// max-age would make his own correction look broken for as long as it lasted; a minute is the price of a cache that
/// cannot lie to him.
/// </summary>
public static class CachedContent
{
    public static IResult Result(HttpContext http, object payload, JsonSerializerOptions options, int seconds = 60)
    {
        var json = JsonSerializer.Serialize(payload, payload.GetType(), options);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)))[..16].ToLowerInvariant();
        var etag = $"\"{hash}\"";
        http.Response.Headers.ETag = etag;
        http.Response.Headers.CacheControl = $"public, max-age={seconds}";
        // A cache keyed on the address alone would answer one workspace's page with another's: the address is the
        // same for every workspace and only the header says which one this is. The language is named for the same
        // reason when it comes from Accept-Language rather than the query string. Without this line the ETag is
        // correct and the cache in front of it is not.
        http.Response.Headers.Vary = "X-Tenant, Accept-Language";
        var asked = http.Request.Headers.IfNoneMatch.ToString();
        if (asked.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Contains(etag))
            return Results.StatusCode(StatusCodes.Status304NotModified);
        return Results.Text(json, "application/json; charset=utf-8");
    }
}
