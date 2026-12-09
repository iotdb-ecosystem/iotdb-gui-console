using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Iotdb.Gui.Console;
using Xunit;

namespace Iotdb.Gui.Console.Tests;

public sealed class IotdbConsoleClientTests
{
    [Fact]
    public async Task TreeQueryMapsColumnOrientedRowsAndAddsTime()
    {
        var capture = new RequestCapture();
        using var client = CreateClient(DataModel.Tree, capture,
            "{\"code\":200,\"expressions\":[\"root.sg.device.temperature\"],\"timestamps\":[100,200],\"values\":[[21.5,22.5]]}");

        var result = await client.ExecuteQueryAsync("SELECT temperature FROM root.sg.device");

        Assert.Equal("/proxy/rest/v2/query", capture.Path);
        Assert.Equal("SELECT temperature FROM root.sg.device", capture.Sql);
        Assert.Equal(2, result.RowCount);
        Assert.Equal(100L, result.Rows[0]["Time"]);
        Assert.Equal(22.5m, result.Rows[1]["root.sg.device.temperature"]);
    }

    [Fact]
    public async Task TableQueryPassesDatabaseAndMapsRowsForGrid()
    {
        var capture = new RequestCapture();
        using var client = CreateClient(DataModel.Table, capture,
            "{\"code\":200,\"column_names\":[\"time\",\"temperature\",\"ok\"],\"column_types\":[\"TIMESTAMP\",\"FLOAT\",\"BOOLEAN\"],\"values\":[[100,21.25,true]]}",
            "telemetry");

        var result = await client.ExecuteQueryAsync("SELECT * FROM sensor_data LIMIT 5");

        Assert.Equal("/proxy/rest/table/v1/query", capture.Path);
        Assert.Equal("telemetry", capture.Database);
        Assert.Equal(1, result.RowCount);
        Assert.Equal(21.25m, result.Rows[0]["temperature"]);
        Assert.Equal(true, result.Rows[0]["ok"]);
    }

    [Fact]
    public async Task CommandUsesNonQueryEndpoint()
    {
        var capture = new RequestCapture();
        using var client = CreateClient(DataModel.Tree, capture, "{\"code\":200}");

        await client.ExecuteCommandAsync("CREATE DATABASE root.sg");

        Assert.Equal("/proxy/rest/v2/nonQuery", capture.Path);
        Assert.Equal("CREATE DATABASE root.sg", capture.Sql);
    }

    [Theory]
    [InlineData(DataModel.Tree, "SHOW TIMESERIES root.sg.**", "/proxy/rest/v2/query")]
    [InlineData(DataModel.Table, "SHOW TABLES", "/proxy/rest/table/v1/query")]
    public async Task MetadataQueryUsesModelSpecificStatement(DataModel model, string expectedSql, string expectedPath)
    {
        var capture = new RequestCapture();
        using var client = CreateClient(model, capture,
            "{\"code\":200,\"column_names\":[\"name\"],\"values\":[]}", "sg");

        await client.GetMetadataAsync();

        Assert.Equal(expectedPath, capture.Path);
        Assert.Equal(expectedSql, capture.Sql);
    }

    [Fact]
    public async Task PageQueryAddsBoundedLimitAndOffset()
    {
        var capture = new RequestCapture();
        using var client = CreateClient(DataModel.Table, capture,
            "{\"code\":200,\"column_names\":[\"time\"],\"values\":[]}", "telemetry");

        await client.GetPageAsync("SELECT time FROM sensor_data", offset: 20, pageSize: 10);

        Assert.Equal("SELECT time FROM sensor_data LIMIT 10 OFFSET 20", capture.Sql);
    }

    [Fact]
    public async Task BasicAuthIsUsedWithoutLeakingCredentialsInErrors()
    {
        var capture = new RequestCapture();
        using var client = CreateClient(DataModel.Tree, capture, "{\"code\":600,\"message\":\"bad SQL\"}");

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => client.ExecuteQueryAsync("SHOW DATABASES"));

        Assert.StartsWith("Basic ", capture.Authorization);
        Assert.Contains("bad SQL", error.Message);
        Assert.DoesNotContain("secret", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task InvalidTreeDatabaseIsRejectedBeforeNetworkRequest()
    {
        using var client = new IotdbConsoleClient(
            new RestConnectionOptions(new Uri("https://server.example"), "user", "secret", DataModel.Tree, "sg;DROP"),
            new HttpClient(new CaptureHandler(new RequestCapture(), "{}")));

        await Assert.ThrowsAsync<ArgumentException>(() => client.GetMetadataAsync());
    }

    private static IotdbConsoleClient CreateClient(DataModel model, RequestCapture capture, string response, string? database = null)
    {
        var options = new RestConnectionOptions(new Uri("https://server.example/proxy/rest/v2/query"), "viewer", "secret", model,
            database, rowLimit: 500);
        return new IotdbConsoleClient(options, new HttpClient(new CaptureHandler(capture, response)));
    }

    private sealed class RequestCapture
    {
        public string? Path { get; set; }
        public string? Sql { get; set; }
        public string? Database { get; set; }
        public string? Authorization { get; set; }
    }

    private sealed class CaptureHandler(RequestCapture capture, string responseBody) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            capture.Path = request.RequestUri?.AbsolutePath;
            capture.Authorization = request.Headers.Authorization?.ToString();
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            using var document = JsonDocument.Parse(body);
            capture.Sql = document.RootElement.GetProperty("sql").GetString();
            if (document.RootElement.TryGetProperty("database", out var database))
            {
                capture.Database = database.GetString();
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseBody, Encoding.UTF8, "application/json")
            };
        }
    }
}
