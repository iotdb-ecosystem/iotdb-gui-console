using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Iotdb.Gui.Console;

public sealed class IotdbConsoleClient : IDisposable
{
    private const int MaximumResponseBytes = 32 * 1024 * 1024;
    private static readonly Regex TreeIdentifier = new("^[A-Za-z0-9_-]+$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex TableIdentifier = new("^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private readonly RestConnectionOptions _options;
    private readonly HttpClient _httpClient;
    private readonly bool _ownsClient;

    public IotdbConsoleClient(RestConnectionOptions options, HttpClient? httpClient = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _httpClient = httpClient ?? new HttpClient();
        _ownsClient = httpClient is null;
    }

    public async Task<QueryResult> ExecuteQueryAsync(string sql, CancellationToken cancellationToken = default)
    {
        ValidateSql(sql, query: true);
        return await SendAsync(sql, isQuery: true, cancellationToken).ConfigureAwait(false);
    }

    public async Task ExecuteCommandAsync(string sql, CancellationToken cancellationToken = default)
    {
        ValidateSql(sql, query: false);
        await SendAsync(sql, isQuery: false, cancellationToken).ConfigureAwait(false);
    }

    public Task<QueryResult> GetDatabasesAsync(CancellationToken cancellationToken = default)
    {
        return ExecuteQueryAsync("SHOW DATABASES", cancellationToken);
    }

    public Task<QueryResult> GetMetadataAsync(CancellationToken cancellationToken = default)
    {
        var database = _options.Database;
        if (string.IsNullOrWhiteSpace(database))
        {
            return GetDatabasesAsync(cancellationToken);
        }

        var sql = _options.Model == DataModel.Tree
            ? $"SHOW TIMESERIES {FormatTreeDatabase(database)}.**"
            : "SHOW TABLES";
        return SendAsync(sql, isQuery: true, cancellationToken);
    }

    public Task<QueryResult> GetPageAsync(string sql, int offset, int pageSize, CancellationToken cancellationToken = default)
    {
        ValidateSql(sql, query: true);
        if (offset < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(offset));
        }

        if (pageSize is < 1 or > 10000)
        {
            throw new ArgumentOutOfRangeException(nameof(pageSize), "Page size must be between 1 and 10000.");
        }

        if (!FirstKeyword(sql).Equals("SELECT", StringComparison.OrdinalIgnoreCase) ||
            Regex.IsMatch(sql, @"\b(LIMIT|OFFSET)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
        {
            throw new ArgumentException("Paged queries must be SELECT statements without an existing LIMIT or OFFSET.", nameof(sql));
        }

        var pagedSql = $"{sql.Trim()} LIMIT {pageSize} OFFSET {offset}";
        return SendAsync(pagedSql, isQuery: true, cancellationToken);
    }

    public void Dispose()
    {
        if (_ownsClient)
        {
            _httpClient.Dispose();
        }
    }

    private async Task<QueryResult> SendAsync(string sql, bool isQuery, CancellationToken cancellationToken)
    {
        var isTableModel = _options.Model == DataModel.Table;
        var endpoint = isTableModel
            ? isQuery ? "rest/table/v1/query" : "rest/table/v1/nonQuery"
            : isQuery ? "rest/v2/query" : "rest/v2/nonQuery";
        var uri = new Uri(_options.BaseUri, endpoint);
        var payload = isTableModel
            ? JsonSerializer.Serialize(new { sql, database = _options.Database ?? string.Empty, row_limit = isQuery ? _options.RowLimit : (int?)null })
            : JsonSerializer.Serialize(new { sql, row_limit = isQuery ? _options.RowLimit : (int?)null });

        using var request = new HttpRequestMessage(HttpMethod.Post, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{_options.Username}:{_options.Password}")));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Content = new StringContent(payload, Encoding.UTF8, "application/json");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_options.Timeout);
        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        var responseBody = await ReadBoundedBodyAsync(response, timeout.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"REST request returned HTTP {(int)response.StatusCode}: {ReadServerMessage(responseBody) ?? response.ReasonPhrase}");
        }

        using var document = JsonDocument.Parse(responseBody);
        var root = document.RootElement;
        ThrowIfServerError(root);
        return isQuery ? ParseResult(root, _options.Model) : EmptyResult();
    }

    private static async Task<string> ReadBoundedBodyAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > MaximumResponseBytes)
            {
                throw new InvalidDataException("REST response exceeds the 32 MiB client limit.");
            }

            await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static QueryResult ParseResult(JsonElement response, DataModel model)
    {
        var data = response.TryGetProperty("data", out var nested) && nested.ValueKind == JsonValueKind.Object ? nested : response;
        var columns = ReadStringArray(data, "expressions", "column_names", "columnNames", "columns");
        var types = ReadStringArray(data, "dataTypeList", "data_type_list", "column_types", "columnTypes", "data_types");
        var rowsElement = ReadProperty(data, "values", "rows");
        var timestamps = ReadArray(data, "timestamps");
        var rows = new List<IReadOnlyDictionary<string, object?>>();

        if (model == DataModel.Table || IsArrayOfObjects(rowsElement))
        {
            ParseRowMajor(rowsElement, columns, rows);
        }
        else
        {
            ParseColumnMajor(rowsElement, columns, timestamps, rows);
        }

        if (columns.Count == 0 && rows.Count > 0)
        {
            columns.AddRange(rows[0].Keys);
        }

        return new QueryResult(columns, types, rows);
    }

    private static void ParseRowMajor(JsonElement values, IReadOnlyList<string> columns, ICollection<IReadOnlyDictionary<string, object?>> rows)
    {
        if (values.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var rowElement in values.EnumerateArray())
        {
            if (rowElement.ValueKind == JsonValueKind.Object)
            {
                rows.Add(rowElement.EnumerateObject().ToDictionary(property => property.Name, property => ReadValue(property.Value)));
                continue;
            }

            if (rowElement.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            var valuesInRow = rowElement.EnumerateArray().ToArray();
            for (var index = 0; index < Math.Min(columns.Count, valuesInRow.Length); index++)
            {
                row[columns[index]] = ReadValue(valuesInRow[index]);
            }

            rows.Add(row);
        }
    }

    private static void ParseColumnMajor(
        JsonElement values,
        List<string> columns,
        JsonElement timestamps,
        ICollection<IReadOnlyDictionary<string, object?>> rows)
    {
        if (values.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        var valueColumns = values.EnumerateArray().ToArray();
        var timestampValues = timestamps.ValueKind == JsonValueKind.Array ? timestamps.EnumerateArray().ToArray() : [];
        var hasTimeColumn = columns.Any(column => column.Equals("time", StringComparison.OrdinalIgnoreCase));
        var rowCount = timestampValues.Length;
        if (rowCount == 0)
        {
            rowCount = valueColumns.Where(column => column.ValueKind == JsonValueKind.Array)
                .Select(column => column.GetArrayLength()).DefaultIfEmpty().Max();
        }

        if (timestampValues.Length > 0 && !hasTimeColumn)
        {
            columns.Insert(0, "Time");
        }

        for (var rowIndex = 0; rowIndex < rowCount; rowIndex++)
        {
            var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            if (timestampValues.Length > rowIndex)
            {
                row[hasTimeColumn ? columns.First(column => column.Equals("time", StringComparison.OrdinalIgnoreCase)) : "Time"] = ReadValue(timestampValues[rowIndex]);
            }

            var columnOffset = timestampValues.Length > 0 && !hasTimeColumn ? 1 : 0;
            for (var columnIndex = 0; columnIndex < Math.Min(valueColumns.Length, columns.Count - columnOffset); columnIndex++)
            {
                var valuesForColumn = valueColumns[columnIndex];
                if (valuesForColumn.ValueKind == JsonValueKind.Array && valuesForColumn.GetArrayLength() > rowIndex)
                {
                    row[columns[columnIndex + columnOffset]] = ReadValue(valuesForColumn[rowIndex]);
                }
            }

            rows.Add(row);
        }
    }

    private static object? ReadValue(JsonElement element)
    {
        return element.ValueKind switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            JsonValueKind.String => element.GetString(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number when element.TryGetInt64(out var integer) => integer,
            JsonValueKind.Number when element.TryGetDecimal(out var decimalValue) => decimalValue,
            JsonValueKind.Number => element.GetDouble(),
            _ => element.ToString()
        };
    }

    private static List<string> ReadStringArray(JsonElement element, params string[] names)
    {
        foreach (var name in names)
        {
            if (element.TryGetProperty(name, out var values) && values.ValueKind == JsonValueKind.Array)
            {
                return values.EnumerateArray().Select(value => value.ToString()).ToList();
            }
        }

        return [];
    }

    private static JsonElement ReadProperty(JsonElement element, params string[] names)
    {
        foreach (var name in names)
        {
            if (element.TryGetProperty(name, out var value))
            {
                return value;
            }
        }

        return default;
    }

    private static JsonElement ReadArray(JsonElement element, string name)
    {
        return element.TryGetProperty(name, out var values) ? values : default;
    }

    private static bool IsArrayOfObjects(JsonElement element)
    {
        return element.ValueKind == JsonValueKind.Array && element.GetArrayLength() > 0 && element[0].ValueKind == JsonValueKind.Object;
    }

    private static void ThrowIfServerError(JsonElement response)
    {
        if (!response.TryGetProperty("code", out var code))
        {
            return;
        }

        if (!int.TryParse(code.ToString(), out var numericCode) || numericCode == 200)
        {
            return;
        }

        var message = ReadServerMessage(response.GetRawText()) ?? "The server rejected the SQL statement.";
        throw new InvalidOperationException($"REST server returned code {numericCode}: {message}");
    }

    private static string? ReadServerMessage(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String)
            {
                return message.GetString();
            }

            if (root.TryGetProperty("desc", out var description) && description.ValueKind == JsonValueKind.String)
            {
                return description.GetString();
            }
        }
        catch (JsonException)
        {
            return null;
        }

        return null;
    }

    private static QueryResult EmptyResult() => new([], [], []);

    private static string FormatTreeDatabase(string database)
    {
        var value = database.StartsWith("root.", StringComparison.Ordinal) ? database : $"root.{database}";
        if (value.Split('.').Length < 2 || value.Split('.').Any(part => !TreeIdentifier.IsMatch(part)))
        {
            throw new ArgumentException("Tree database paths must contain simple identifiers.", nameof(database));
        }

        return value;
    }

    private static void ValidateSql(string sql, bool query)
    {
        if (string.IsNullOrWhiteSpace(sql) || sql.Contains(';'))
        {
            throw new ArgumentException("Provide one non-empty SQL statement without a trailing delimiter.", nameof(sql));
        }

        var keyword = FirstKeyword(sql);
        var isQuery = keyword is "SELECT" or "SHOW" or "DESCRIBE" or "DESC" or "EXPLAIN" or "LIST";
        if (query != isQuery)
        {
            throw new ArgumentException(query ? "A read query is required." : "A non-query statement is required.", nameof(sql));
        }
    }

    private static string FirstKeyword(string sql)
    {
        var trimmed = Regex.Replace(sql, @"\A(?:\s|--[^\r\n]*(?:\r?\n|$)|/\*.*?\*/)*", string.Empty,
            RegexOptions.Singleline | RegexOptions.CultureInvariant);
        var match = Regex.Match(trimmed, @"\A([A-Za-z]+)", RegexOptions.CultureInvariant);
        return match.Success ? match.Groups[1].Value.ToUpperInvariant() : string.Empty;
    }
}
