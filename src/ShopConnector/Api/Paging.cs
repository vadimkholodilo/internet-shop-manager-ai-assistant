using System.Globalization;

namespace ShopConnector.Api;

/// <summary>The product listing's query parameters (research R5): page from 1, page size 1 to 500.</summary>
internal static class Paging
{
    public const string PageParameter = "page";
    public const string PageSizeParameter = "pageSize";
    public const int DefaultPage = 1;
    public const int DefaultPageSize = 100;
    public const int MaxPageSize = 500;

    /// <summary>The values, or an entry per bad parameter for the invalid-request problem.</summary>
    public static (int Page, int PageSize, Dictionary<string, string[]> Errors) Parse(string? page, string? pageSize)
    {
        var errors = new Dictionary<string, string[]>();
        var pageValue = ParseOne(page, DefaultPage, PageParameter, 1, int.MaxValue, "Must be a whole number, 1 or more.", errors);
        var pageSizeValue = ParseOne(pageSize, DefaultPageSize, PageSizeParameter, 1, MaxPageSize, $"Must be a whole number from 1 to {MaxPageSize}.", errors);
        return (pageValue, pageSizeValue, errors);
    }

    private static int ParseOne(string? text, int defaultValue, string name, int min, int max, string message, Dictionary<string, string[]> errors)
    {
        if (text is null)
        {
            return defaultValue;
        }
        if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value >= min && value <= max)
        {
            return value;
        }

        errors[name] = [message];
        return defaultValue;
    }
}
