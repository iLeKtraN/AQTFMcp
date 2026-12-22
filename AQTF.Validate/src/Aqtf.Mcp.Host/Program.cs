using Aqtf.Mcp.Documents;
using Aqtf.Mcp.Host;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

// aqtf-mcp --root <vault folder>        (or set AQTF_ROOT)
//          [--write]                    (or set AQTF_WRITE=1) enables the staging tools; without it the server is read-only
//          [--studies <folder>]         (or set AQTF_STUDIES) lets compare_documents read the companion documents; read-only
// Speaks MCP over stdio. stdout carries protocol messages only; all logging goes to stderr.

var builder = Host.CreateApplicationBuilder(args);
builder.Logging.SetMinimumLevel(LogLevel.Warning);   // override with Logging__LogLevel__Default=Information when debugging
builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);
builder.Services.Configure<ConsoleLifetimeOptions>(o => o.SuppressStatusMessages = true);

var root = builder.Configuration["root"] ?? builder.Configuration["AQTF_ROOT"];
if (string.IsNullOrWhiteSpace(root))
{
    Console.Error.WriteLine("aqtf-mcp: no vault root. Pass --root <folder> or set AQTF_ROOT.");
    return 1;
}

DocumentStore store;
try { store = new DocumentStore(root); }
catch (DirectoryNotFoundException ex)
{
    Console.Error.WriteLine($"aqtf-mcp: {ex.Message}");
    return 1;
}

CompanionStore companions;
try { companions = new CompanionStore(builder.Configuration["studies"] ?? builder.Configuration["AQTF_STUDIES"]); }
catch (DirectoryNotFoundException ex)
{
    Console.Error.WriteLine($"aqtf-mcp: {ex.Message}. compare_documents will read the vault only.");      // no reason to lose the other tools
    companions = new CompanionStore(null);
}

var write = args.Contains("--write", StringComparer.OrdinalIgnoreCase)
            || builder.Configuration["write"] is "1" or "true" or "True"
            || builder.Configuration["AQTF_WRITE"] is "1" or "true" or "True";
builder.Services.AddAqtfMcpServer(store, write, companions).WithStdioServerTransport();

await builder.Build().RunAsync();
return 0;
