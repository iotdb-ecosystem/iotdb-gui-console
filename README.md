> **Archived.** Consolidated into [`iotdb-data-browser`](https://github.com/iotdb-ecosystem/iotdb-data-browser) and [`iotdb-rest-dashboard`](https://github.com/iotdb-ecosystem/iotdb-rest-dashboard).

# IoTDB GUI Console Client

A small .NET client for connection panels, metadata explorers, and paged result grids. It supports both the Tree model and the Table model over REST.

## Features

- HTTP Basic authentication, configurable timeouts, and a bounded result size.
- Separate Tree and Table endpoints, including Table database context.
- Database and model-specific metadata browsing.
- Query result mapping to columns and rows suitable for a GUI grid.
- Bounded `SELECT` paging and non-query commands for write workflows.
- Injectable `HttpClient` for application composition and deterministic tests.

## Usage

```csharp
var options = new RestConnectionOptions(
    new Uri("https://localhost:18080"),
    Environment.GetEnvironmentVariable("IOTDB_USER")!,
    Environment.GetEnvironmentVariable("IOTDB_PASSWORD")!,
    DataModel.Table,
    database: "telemetry");

using var client = new IotdbConsoleClient(options);
var tables = await client.GetMetadataAsync();
var page = await client.GetPageAsync("SELECT time, temperature FROM sensor_data", 0, 100);
```

For Tree mode, set `DataModel.Tree` and provide a database name such as `root.telemetry`. Use `ExecuteCommandAsync` for schema and write statements. The library deliberately accepts SQL supplied by the application; it does not interpolate user values into SQL.

## Build and test

```sh
dotnet test Iotdb.Gui.Console.Tests/Iotdb.Gui.Console.Tests.csproj
```

Tests use an in-memory HTTP handler and do not require a running server.

## Provenance

This project is the Apache IoTDB counterpart of [`ericyangpan/TDengineGUI`](https://github.com/ericyangpan/TDengineGUI), a TDengine GUI tool integration. Upstream is licensed under CC0-1.0; any upstream code adapted for IoTDB remains under that license. Attribution is recorded in [NOTICE](NOTICE).
