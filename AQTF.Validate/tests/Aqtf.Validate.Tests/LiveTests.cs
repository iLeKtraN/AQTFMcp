using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

/// <summary>
/// Smoke tests against the live vault (the real Docs folder), through a read-only server.
/// Unlike the fixture tests, these pin nothing about the document's content: they check that whatever
/// the current framework is, the tools can read all of it and the vault is in a publishable state.
/// The vault is AQTF_ROOT if set, otherwise the nearest 'Docs' folder above the test binary that holds
/// a changelog. If neither is found the tests are not registered and the runner says so.
/// </summary>
internal static class LiveTests
{
    private static Task<CallToolResult> Tool(McpClient c, string name, Dictionary<string, object?> args) => McpTests.Call(c, name, args);
    private static JsonElement Sc(CallToolResult r) => r.StructuredContent!.Value;

    public static string? FindVault()
    {
        var env = Environment.GetEnvironmentVariable("AQTF_ROOT");
        if (!string.IsNullOrWhiteSpace(env)) return Directory.Exists(env) ? Path.GetFullPath(env) : null;
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        {
            var docs = Path.Combine(d.FullName, "Docs");
            if (Directory.Exists(docs) && Directory.EnumerateFiles(docs, "*CHANGELOG*.md").Any()) return docs;
        }
        return null;
    }

    public static void Register(Action<string, Action> test, Action<bool, string> isTrue, string vault)
    {
        // write: false — the live vault is only ever read here; the staging tools are not even offered.
        T Run<T>(Func<McpClient, Task<T>> body) => McpTests.WithSession(vault, body, write: false);

        string? current = null;
        string Current() => current ??= Run(async c =>
        {
            var docs = Sc(await Tool(c, "list_documents", new())).GetProperty("documents").EnumerateArray().ToList();
            return docs.Single(d => d.GetProperty("current").GetBoolean()).GetProperty("version").GetString()!;
        });

        test("L1 live: one current framework, it is the highest version, and the changelog is present", () => Run(async c =>
        {
            var r = await Tool(c, "list_documents", new());
            isTrue(r.IsError != true, "list_documents failed");
            var docs = Sc(r).GetProperty("documents").EnumerateArray().ToList();
            var frameworks = docs.Where(d => d.GetProperty("kind").GetString() == "framework").ToList();
            isTrue(frameworks.Count > 0, "no framework in the vault");
            var cur = frameworks.Where(d => d.GetProperty("current").GetBoolean()).ToList();
            isTrue(cur.Count == 1, $"expected exactly one current framework, got {cur.Count}");
            var highest = frameworks.Select(d => Version.Parse(d.GetProperty("version").GetString()!)).Max();
            isTrue(Version.Parse(cur[0].GetProperty("version").GetString()!) == highest, "current is not the highest version");
            isTrue(docs.Count(d => d.GetProperty("kind").GetString() == "changelog" && d.GetProperty("file").GetString()!.StartsWith("A_Quantum")) == 1,
                "framework changelog missing or duplicated");
            return 0;
        }));

        // The final phase needs a version above its baseline, so a self-comparison runs pre-bump; the changelog's
        // agreement with the header (what V503 checks in the final phase) is covered by L4.
        test("L2 live: the current framework validates cleanly against itself (no fail, error or warning)", () => Run(async c =>
        {
            var v = Current();
            var r = await Tool(c, "validate", new() { ["target"] = v, ["baseline"] = v, ["show"] = 5 });
            isTrue(r.IsError != true, McpTests.Text(r));
            var s = Sc(r).GetProperty("summary");
            var bad = s.GetProperty("fail").GetInt32() + s.GetProperty("error").GetInt32() + s.GetProperty("warn").GetInt32();
            isTrue(Sc(r).GetProperty("gate").GetString() == "open" && bad == 0, $"v{v} is not clean as published:\n{McpTests.Text(r)}");
            return 0;
        }));

        test("L3 live: every section of the current framework reads back with its text", () => Run(async c =>
        {
            var outline = await Tool(c, "get_section", new() { ["depth"] = 4 });
            isTrue(outline.IsError != true, McpTests.Text(outline));
            var sections = Sc(outline).GetProperty("sections").EnumerateArray().ToList();
            isTrue(sections.Count > 20, $"outline has only {sections.Count} entries");
            var problems = new List<string>();
            foreach (var sec in sections)
            {
                var num = sec.GetProperty("num").ValueKind == JsonValueKind.String ? sec.GetProperty("num").GetString() : null;
                var selector = string.IsNullOrEmpty(num) ? sec.GetProperty("title").GetString()! : num;
                var offset = 0; var chars = 0; var pages = 0;
                while (true)
                {
                    var r = await Tool(c, "get_section", new() { ["section"] = selector, ["maxChars"] = 100000, ["offset"] = offset });
                    if (r.IsError == true) { problems.Add($"{selector}: {McpTests.Text(r)}"); break; }
                    var sc = Sc(r);
                    if (!sc.TryGetProperty("text", out var t) || string.IsNullOrWhiteSpace(t.GetString())) { problems.Add($"{selector}: no text"); break; }
                    chars += t.GetString()!.Length; pages++;
                    if (!sc.GetProperty("truncated").GetBoolean()) break;
                    offset = sc.GetProperty("nextOffset").GetInt32();
                    if (pages > 50) { problems.Add($"{selector}: paging did not finish"); break; }
                }
            }
            isTrue(problems.Count == 0, $"{problems.Count} of {sections.Count} sections failed:\n  " + string.Join("\n  ", problems.Take(10)));
            return 0;
        }));

        test("L4 live: the newest changelog entry is the current version, and it reads back", () => Run(async c =>
        {
            var v = Current();
            var outline = await Tool(c, "get_section", new() { ["document"] = "changelog", ["depth"] = 4 });
            isTrue(outline.IsError != true, McpTests.Text(outline));
            var newest = Sc(outline).GetProperty("sections").EnumerateArray().Last().GetProperty("num").GetString();
            isTrue(newest == v, $"newest changelog entry is {newest}, but the current framework is {v}");
            var r = await Tool(c, "get_section", new() { ["document"] = "changelog", ["section"] = v });
            isTrue(r.IsError != true, McpTests.Text(r));
            var text = Sc(r).GetProperty("text").GetString()!;
            isTrue(text.StartsWith($"*Version {v}:"), $"entry for {v} does not start as expected: {text[..Math.Min(80, text.Length)]}");
            return 0;
        }));
    }
}
