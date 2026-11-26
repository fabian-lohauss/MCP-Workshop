using HelloMcp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;

var builder = Host.CreateApplicationBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);
builder.Logging.AddFilter("ModelContextProtocol", LogLevel.Warning);
builder.Services.AddMcpServer()
    .WithStdioServerTransport()
    .WithTools<HelloTools>();

await builder.Build().RunAsync();
