namespace DunckOps.Application.Common.Helpers;

public static class PaginationHelper
{
    public const int MaxPageSize = 100;
    public const int DefaultPageSize = 10;
    public const int DefaultPage = 1;

    public static (int Page, int PageSize) Normalize(int page, int pageSize)
    {
        var normalizedPage = page < 1 ? DefaultPage : page;
        var normalizedPageSize = pageSize < 1 ? DefaultPageSize : pageSize > MaxPageSize ? MaxPageSize : pageSize;
        return (normalizedPage, normalizedPageSize);
    }
}
