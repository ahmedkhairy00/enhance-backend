namespace Enhance.Api.Common;

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int Total)
{
    public int TotalPages => PageSize <= 0 ? 0 : (int)Math.Ceiling(Total / (double)PageSize);
}

public static class Paging
{
    public static (int Page, int PageSize, int Skip) Normalize(int page, int pageSize, int maxPageSize = 100)
    {
        var p = page < 1 ? 1 : page;
        var size = pageSize < 1 ? 12 : Math.Min(pageSize, maxPageSize);
        return (p, size, (p - 1) * size);
    }
}
