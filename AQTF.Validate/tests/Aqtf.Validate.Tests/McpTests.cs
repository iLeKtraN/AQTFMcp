using System.IO.Pipelines;
using System.Text.Json;
using Aqtf.Mcp.Documents;
using Aqtf.Mcp.Host;
using Aqtf.Validate;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

/// <summary>
/// MCP tests through the official SDK: a real host (the same wiring the executable uses) on in-memory pipes,
/// talked to by the SDK's own client. Protocol plumbing is the SDK's job; these tests cover our tools and wiring.
/// </summary>
internal static class McpTests
{
    internal sealed class Session : IAsyncDisposable
    {
        public required IHost Host { get; init; }
        public required McpClient Client { get; init; }
        public async ValueTask DisposeAsync() { await Client.DisposeAsync(); await Host.StopAsync(); Host.Dispose(); }
    }

    internal static async Task<Session> StartAsync(string vaultDir, bool write = false, string? studies = null)
    {
        Pipe toServer = new(), toClient = new();
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddAqtfMcpServer(new DocumentStore(vaultDir), write, new CompanionStore(studies))
            .WithStreamServerTransport(toServer.Reader.AsStream(), toClient.Writer.AsStream());
        var host = builder.Build();
        await host.StartAsync();
        var client = await McpClient.CreateAsync(new StreamClientTransport(toServer.Writer.AsStream(), toClient.Reader.AsStream()));
        return new Session { Host = host, Client = client };
    }

    internal static T WithSession<T>(string vault, Func<McpClient, Task<T>> body, bool write = false, string? studies = null) => Task.Run(async () =>
    {
        await using var s = await StartAsync(vault, write, studies);
        return await body(s.Client);
    }).GetAwaiter().GetResult();

    internal static Task<CallToolResult> Call(McpClient c, string tool, Dictionary<string, object?> args) =>
        c.CallToolAsync(tool, args).AsTask();

    internal static string Text(CallToolResult r) => ((TextContentBlock)r.Content[0]).Text;

    internal static string Vault(string frameworkText, params (string Name, string Text)[] extra)
    {
        var dir = Directory.CreateTempSubdirectory("aqtf-vault-").FullName;
        File.WriteAllText(Path.Combine(dir, "A_Quantum-Theological_Framework_v2_07.md"), frameworkText);
        File.WriteAllText(Path.Combine(dir, "A_Quantum-Theological_Framework_CHANGELOG.md"), "# changelog\n");
        File.WriteAllText(Path.Combine(dir, "notes.md"), "not a QTF document\n");
        foreach (var (n, t) in extra) File.WriteAllText(Path.Combine(dir, n), t);
        return dir;
    }

    private static string InsertInSection(string text, string num, string sentence)
    {
        var d = new Doc(text);
        var (_, hi) = d.Subtree(num);
        var lines = d.L.ToList();
        lines.InsertRange(hi - 1, new[] { "", sentence });
        return string.Join("\n", lines);
    }

    public static void Register(Action<string, Action> test, Action<bool, string> isTrue, string fw, string? fw201 = null)
    {
        test("M1 server identifies itself and advertises tools", () => WithSession(Vault("# x"), async c =>
        {
            isTrue(c.ServerInfo?.Name == "aqtf-mcp", $"server name was '{c.ServerInfo?.Name}'");
            isTrue(c.ServerCapabilities.Tools is not null, "tools capability");
            isTrue(!string.IsNullOrEmpty(c.ServerInstructions), "instructions");
            return await Task.FromResult(0);
        }));

        test("M3 tool schemas come out as designed (names, read-only hints, required args)", () => WithSession(Vault("# x"), async c =>
        {
            var tools = await c.ListToolsAsync();
            var names = tools.Select(t => t.Name).OrderBy(x => x).ToList();
            isTrue(names.SequenceEqual(new[] { "compare_documents", "draft_consistency_check", "find_references", "get_section", "list_documents", "search", "stage_status", "status_check", "validate" }), string.Join(",", names));
            foreach (var t in tools)
            {
                isTrue(t.ProtocolTool.Annotations?.ReadOnlyHint == true, $"{t.Name} readOnlyHint");
                isTrue(t.ProtocolTool.Annotations?.DestructiveHint == false, $"{t.Name} destructiveHint");
                isTrue(!string.IsNullOrWhiteSpace(t.Description), $"{t.Name} description");
            }
            var schema = tools.Single(t => t.Name == "validate").JsonSchema;
            var props = schema.GetProperty("properties");
            foreach (var p in new[] { "target", "baseline", "scope", "absent", "present", "show" })
                isTrue(props.TryGetProperty(p, out var pp) && pp.TryGetProperty("description", out _), $"property {p} with description");
            var required = schema.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToList();
            isTrue(required.SequenceEqual(new[] { "target" }), $"required was [{string.Join(",", required)}]");
            return 0;
        }));

        test("M4 list_documents classifies files and marks the current framework", () => WithSession(
            Vault(fw, ("A_Quantum-Theological_Framework_v2_08.md", fw)), async c =>
        {
            var r = await Call(c, "list_documents", new());
            isTrue(r.IsError != true, "not an error");
            var docs = r.StructuredContent!.Value.GetProperty("documents").EnumerateArray().ToList();
            isTrue(docs.Count == 3, $"expected 3 documents (2 frameworks + changelog), got {docs.Count}");
            var current = docs.Single(d => d.GetProperty("current").GetBoolean());
            isTrue(current.GetProperty("version").GetString() == "2.08", "highest version is current");
            isTrue(docs.Any(d => d.GetProperty("kind").GetString() == "changelog"), "changelog classified");
            isTrue(!docs.Any(d => d.GetProperty("file").GetString() == "notes.md"), "unrelated markdown ignored");
            return 0;
        }));

        test("M5 validate: identical documents leave the gate open", () => WithSession(Vault(fw, ("draft.md", fw)), async c =>
        {
            var r = await Call(c, "validate", new() { ["target"] = "draft.md" });
            isTrue(r.IsError != true, "not a tool error");
            isTrue(r.StructuredContent!.Value.GetProperty("gate").GetString() == "open", "gate open");
            isTrue(Text(r).Contains("GATE OPEN"), "text says OPEN");
            return 0;
        }));

        test("M6 validate: an uncovered new citation closes the gate and names the finding", () => WithSession(
            Vault(fw, ("draft.md", InsertInSection(fw, "8.10", "Compare Psalm 119:105."))), async c =>
        {
            var r = await Call(c, "validate", new() { ["target"] = "draft.md", ["baseline"] = "2.07" });
            var sc = r.StructuredContent!.Value;
            isTrue(sc.GetProperty("gate").GetString() == "closed", "gate closed");
            isTrue(sc.GetProperty("new").GetProperty("V201").EnumerateArray().Any(x => x.GetProperty("key").GetString()!.Contains("Psalm 119:105")), "V201 names the reference");
            isTrue(Text(r).Contains("Psalm 119:105"), "text names the reference");
            return 0;
        }));

        test("M7 validate: absent/present terms feed V214", () => WithSession(Vault(fw, ("draft.md", fw)), async c =>
        {
            var r = await Call(c, "validate", new() { ["target"] = "draft.md", ["absent"] = new[] { "sumer" }, ["present"] = new[] { "Zzyzx" } });
            var sc = r.StructuredContent!.Value;
            isTrue(sc.GetProperty("gate").GetString() == "closed", "closed by sweep");
            isTrue(sc.GetProperty("sweep").GetArrayLength() == 2, "both sweep findings (accent-insensitive 'sumer' matches Sümer)");
            return 0;
        }));

        test("M8 bad input is a tool error the model can read, not a protocol failure", () => WithSession(Vault(fw, ("draft.md", fw)), async c =>
        {
            async Task<string> Err(Dictionary<string, object?> args)
            {
                try
                {
                    var r = await Call(c, "validate", args);
                    isTrue(r.IsError == true, $"expected isError for {JsonSerializer.Serialize(args)}");
                    return Text(r);
                }
                catch (McpException ex) { return ex.Message; }           // the SDK may surface argument-binding failures this way
            }
            isTrue((await Err(new())).Length > 0, "missing target is reported");
            isTrue((await Err(new() { ["target"] = "../outside.md" })).Contains("outside the vault"), "traversal");
            isTrue((await Err(new() { ["target"] = Path.Combine(Path.GetTempPath(), "x.md") })).Contains("outside the vault"), "absolute path outside");
            isTrue((await Err(new() { ["target"] = "draft.txt" })).Contains("Only .md"), "extension");
            isTrue((await Err(new() { ["target"] = "missing.md" })).Contains("not found"), "missing file");
            isTrue((await Err(new() { ["target"] = "9.99" })).Contains("No framework version 9.99"), "unknown version");
            isTrue((await Err(new() { ["target"] = "draft.md", ["scope"] = "wide" })).Contains("'scope'"), "scope");
            isTrue((await Err(new() { ["target"] = "draft.md", ["show"] = 0 })).Contains("between 1 and 200"), "show range");
            isTrue((await Err(new() { ["target"] = "draft.md", ["absent"] = "oops" })).Length > 0, "wrong-typed absent");
            return 0;
        }));

        test("M9 unknown tool is rejected", () => WithSession(Vault("# x"), async c =>
        {
            try
            {
                var r = await Call(c, "nope", new());
                isTrue(r.IsError == true, "unknown tool must not succeed");
            }
            catch (McpException) { }
            return 0;
        }));

        test("M11 vault path guard rejects symlinks that escape the root", () =>
        {
            if (OperatingSystem.IsWindows()) return;                 // symlink creation needs privileges there
            var outside = Directory.CreateTempSubdirectory("aqtf-outside-").FullName;
            File.WriteAllText(Path.Combine(outside, "secret.md"), "secret");
            var dir = Vault("# x");
            File.CreateSymbolicLink(Path.Combine(dir, "link.md"), Path.Combine(outside, "secret.md"));
            WithSession(dir, async c =>
            {
                var r = await Call(c, "validate", new() { ["target"] = "link.md" });
                isTrue(r.IsError == true && Text(r).Contains("outside the vault"), "symlink escape blocked");
                return 0;
            });
        });

        test("M12 real delta: v2.01 -> v2.07 is closed by exactly the two redundant §21.4 entries (and resolves one V202)", () =>
        {
            if (fw201 is null) return;                                // needs the v2.01 file: pass as 2nd argument or AQTF_FRAMEWORK_V201
            var dir = Vault(fw, ("A_Quantum-Theological_Framework_v2_01.md", fw201));
            WithSession(dir, async c =>
            {
                var r = await Call(c, "validate", new() { ["target"] = "2.07", ["baseline"] = "2.01" });
                var sc = r.StructuredContent!.Value;
                isTrue(sc.GetProperty("gate").GetString() == "closed", "gate closed");
                var v204 = sc.GetProperty("new").GetProperty("V204").EnumerateArray().Select(x => x.GetProperty("key").GetString()!).ToList();
                isTrue(v204.Count == 2 && v204.Any(k => k.Contains("Genesis 11:10-11")) && v204.Any(k => k.Contains("Genesis 11:12-13")), $"V204: {string.Join(" | ", v204)}");
                isTrue(sc.GetProperty("relations").GetProperty("V202").GetProperty("resolved").GetInt32() >= 1, "V202 resolved");
                return 0;
            });
        });
    }
}
