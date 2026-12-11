> **已归档。** 功能已合并到 [`iotdb-data-browser`](https://github.com/iotdb-ecosystem/iotdb-data-browser) 与 [`iotdb-rest-dashboard`](https://github.com/iotdb-ecosystem/iotdb-rest-dashboard)。

# IoTDB GUI 控制台客户端

面向连接面板、元数据浏览器和分页结果网格的轻量 .NET 客户端，通过 REST 同时支持树模型与表模型。

## 功能

- HTTP Basic 认证、可配置超时和有界结果大小。
- 区分树模型与表模型的 REST 端点，并支持表模型数据库上下文。
- 查询数据库及模型对应的元数据。
- 将查询结果映射为适合 GUI 网格展示的列和行。
- 支持有界 `SELECT` 分页，以及用于写入流程的非查询命令。
- 可注入 `HttpClient`，方便应用组合和确定性测试。

## 用法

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

树模型使用 `DataModel.Tree`，数据库可填写 `root.telemetry`。通过 `ExecuteCommandAsync` 执行建模和写入语句。库接受应用提供的 SQL，不会把用户值拼接到 SQL 中。

## 构建与测试

```sh
dotnet test Iotdb.Gui.Console.Tests/Iotdb.Gui.Console.Tests.csproj
```

测试使用内存 HTTP handler，不需要启动服务端。

## 上游来源

本项目是 [`ericyangpan/TDengineGUI`](https://github.com/ericyangpan/TDengineGUI) 的 Apache IoTDB 对应实现，该上游是面向 TDengine 的 GUI 集成。上游采用 CC0-1.0 协议，本项目改编自上游的部分沿用该协议，署名见 [NOTICE](NOTICE)。
