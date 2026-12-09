namespace Iotdb.Gui.Console;

public sealed record RestConnectionOptions
{
    public RestConnectionOptions(
        Uri baseUri,
        string username,
        string password,
        DataModel model,
        string? database = null,
        TimeSpan? timeout = null,
        int rowLimit = 1000)
    {
        ArgumentNullException.ThrowIfNull(baseUri);
        if (!baseUri.IsAbsoluteUri || (baseUri.Scheme != Uri.UriSchemeHttp && baseUri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException("The REST address must be an absolute HTTP or HTTPS URI.", nameof(baseUri));
        }

        if (!string.IsNullOrEmpty(baseUri.UserInfo) || !string.IsNullOrEmpty(baseUri.Query) || !string.IsNullOrEmpty(baseUri.Fragment))
        {
            throw new ArgumentException("Keep credentials and query values outside the REST address.", nameof(baseUri));
        }

        if (string.IsNullOrWhiteSpace(username))
        {
            throw new ArgumentException("A user name is required.", nameof(username));
        }

        if (password is null)
        {
            throw new ArgumentNullException(nameof(password));
        }

        var effectiveTimeout = timeout ?? TimeSpan.FromSeconds(15);
        if (effectiveTimeout <= TimeSpan.Zero || effectiveTimeout > TimeSpan.FromMinutes(2))
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), "Timeout must be positive and no longer than two minutes.");
        }

        if (rowLimit is < 1 or > 10000)
        {
            throw new ArgumentOutOfRangeException(nameof(rowLimit), "Row limit must be between 1 and 10000.");
        }

        BaseUri = NormalizeBaseUri(baseUri);
        Username = username;
        Password = password;
        Model = model;
        Database = database;
        Timeout = effectiveTimeout;
        RowLimit = rowLimit;
    }

    public Uri BaseUri { get; }

    public string Username { get; }

    public string Password { get; }

    public DataModel Model { get; }

    public string? Database { get; }

    public TimeSpan Timeout { get; }

    public int RowLimit { get; }

    private static Uri NormalizeBaseUri(Uri uri)
    {
        var path = uri.AbsolutePath.TrimEnd('/');
        var suffixes = new[]
        {
            "/rest/v2/query", "/rest/v2/nonQuery", "/rest/v2",
            "/rest/table/v1/query", "/rest/table/v1/nonQuery", "/rest/table/v1"
        };

        foreach (var suffix in suffixes)
        {
            if (path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                path = path[..^suffix.Length];
                break;
            }
        }

        var builder = new UriBuilder(uri)
        {
            Path = string.IsNullOrEmpty(path) ? "/" : path + "/"
        };
        return builder.Uri;
    }
}
