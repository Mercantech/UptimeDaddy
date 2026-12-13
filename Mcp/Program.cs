using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using UptimeDaddy.Mcp;

if (args is ["--login" or "--logout"])
    return await Login.RunAsync(args[0]);

var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    DisableDefaults = true
});
// Stdout belongs exclusively to the MCP transport. Never trace request bodies.
builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace)
    .SetMinimumLevel(LogLevel.Warning)
    .AddFilter("ModelContextProtocol.Server", LogLevel.Critical);
builder.Services.AddSingleton<UptimeApi>();
builder.Services.AddMcpServer().WithStdioServerTransport().WithTools<PortfolioTools>();
await builder.Build().RunAsync();
return 0;
