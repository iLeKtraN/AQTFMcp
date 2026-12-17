using Aqtf.Mcp.Documents;
using Aqtf.Mcp.Staging;
using Aqtf.Mcp.Tools;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;

namespace Aqtf.Mcp.Host;

/// <summary>Service registration shared by the executable and the tests, so the tests exercise the real wiring.</summary>
public static class ServerSetup
{
    public const string ServerName = "aqtf-mcp";

    /// <param name="write">Registers the tools that change anything (stage_edit, bump_version, append_changelog, stage_discard, and promote). Off by default.</param>
    public static IMcpServerBuilder AddAqtfMcpServer(this IServiceCollection services, DocumentStore store, bool write = false)
    {
        services.AddSingleton(store);
        services.AddSingleton(new StageService(store, write));
        var builder = services
            .AddMcpServer(o =>
            {
                o.ServerInfo = new Implementation { Name = ServerName, Version = typeof(DocumentStore).Assembly.GetName().Version?.ToString(3) ?? "0.1.0" };
                o.ServerInstructions =
                    "Tools over A Quantum-Theological Framework documents. Use list_documents to see what is in the vault, " +
                    "get_section, search and find_references to read it, and validate to check an edited framework file against a baseline before accepting it." +
                    (write
                        ? " Editing is staged: call stage_status first; stage_edit changes only a staged copy (one stage at a time) and reports validate after each edit. " +
                          "Read the staged text with document 'stage'. Nothing here changes the live documents, and the author approves every change before it is staged."
                        : " This server is read-only.");
            })
            // Tools are named explicitly (not scanned) so the write tools exist only when writing is switched on.
            .WithTools<ListDocumentsTool>()
            .WithTools<GetSectionTool>()
            .WithTools<SearchTool>()
            .WithTools<FindReferencesTool>()
            .WithTools<ValidateTool>()
            .WithTools<StageStatusTool>()
            .WithTools<DraftConsistencyTool>();
        if (write)
            builder.WithTools<StageEditTool>().WithTools<StageDiscardTool>().WithTools<BumpVersionTool>().WithTools<AppendChangelogTool>().WithTools<PromoteTool>();
        return builder;
    }
}
