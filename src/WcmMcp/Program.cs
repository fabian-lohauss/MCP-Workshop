using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;
using WcmMcp;

if (!OperatingSystem.IsWindows())
{
    Console.Error.WriteLine("WCM-MCP requires Windows.");
    return 1;
}

var builder = Host.CreateApplicationBuilder(args);
builder.Logging.ClearProviders();
builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);
// Protocol traces can contain tool arguments and results, including secrets.
builder.Logging.AddFilter("ModelContextProtocol", LogLevel.Warning);
builder.Services.AddMcpServer()
    .WithStdioServerTransport()
    .WithTools<CredentialTools>()
    .WithTools<ContainerTools>()
    .WithToolInputValidation();

await builder.Build().RunAsync();
return 0;
