// GolfAssist MCP server over stdio (for Claude Desktop, VS Code, Cursor and other MCP clients).
// Logs go to stderr so stdout stays a clean JSON-RPC channel.
using GolfAssist.Mcp;
using GolfAssist.Providers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

var builder = Host.CreateApplicationBuilder(args);
builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
builder.Services.AddGolfAssist(builder.Configuration);
builder.Services
    .AddMcpServer(o => o.ServerInfo = new() { Name = "golf-assist", Version = GolfAssist.Core.Observability.Telemetry.Version })
    .WithStdioServerTransport()
    .WithTools<CourseTools>(GolfAssist.Core.Data.Json.Options)
    .WithTools<AskTools>(GolfAssist.Core.Data.Json.Options);
await builder.Build().RunAsync();
