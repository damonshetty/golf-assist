namespace GolfAssist.Core.Data;

/// <summary>Rewrites exported listing URLs (often http://localhost:8083/places/...) to a public origin, keeping the path.</summary>
public static class ListingUrls
{
    public static string Rewrite(string listingUrl, string? listingBaseUrl)
    {
        if (string.IsNullOrWhiteSpace(listingUrl) || string.IsNullOrWhiteSpace(listingBaseUrl))
            return listingUrl;
        if (!Uri.TryCreate(listingBaseUrl.Trim(), UriKind.Absolute, out var basis))
            return listingUrl;

        string path;
        if (Uri.TryCreate(listingUrl, UriKind.Absolute, out var current))
            path = current.PathAndQuery;
        else if (listingUrl.StartsWith('/'))
            path = listingUrl;
        else
            return listingUrl;

        if (string.IsNullOrEmpty(path) || path[0] != '/') path = "/" + path;
        return new Uri(basis, path).ToString();
    }

    public static Course Apply(Course course, string? listingBaseUrl)
    {
        var next = Rewrite(course.ListingUrl, listingBaseUrl);
        return next == course.ListingUrl ? course : course with { ListingUrl = next };
    }
}
