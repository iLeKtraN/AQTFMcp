using System.Text;
using System.Text.Json;
using Aqtf.Mcp.Status;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

/// <summary>status_check and status_header: the STATUS document's "Last updated" line.</summary>
internal static class StatusTests
{
    private const string StatusName = "AQTF - STATUS.md";
    private static readonly byte[] Bom = [0xEF, 0xBB, 0xBF];

    private static string Status(string header, string nl = "\n") =>
        string.Join(nl, "# AQTF — Status", "", "Rolling status (accents: Sümer, “quotes”).", "", header, "", "## Open", "", "- an item", "");

    private static Task<CallToolResult> Tool(McpClient c, string name, Dictionary<string, object?> args) => McpTests.Call(c, name, args);
    private static JsonElement Sc(CallToolResult r) => r.StructuredContent!.Value;
    private static string Txt(CallToolResult r) => McpTests.Text(r);
    private static string Today() => DateOnly.FromDateTime(DateTime.Now).ToString("yyyy-MM-dd");

    private static string VaultWith(string fw, byte[] status)
    {
        var v = McpTests.Vault(fw);
        File.WriteAllBytes(Path.Combine(v, StatusName), status);
        return v;
    }

    public static void Register(Action<string, Action> test, Action<bool, string> isTrue, string fw)
    {
        test("S1 status_check is read-only and reports version and date drift; status_header needs write mode", () =>
        {
            var v = VaultWith(fw, Encoding.UTF8.GetBytes(Status("*Last updated: 2020-01-01, at framework v2.19.*")));
            var before = File.ReadAllBytes(Path.Combine(v, StatusName));
            McpTests.WithSession(v, async c =>
            {
                var names = (await c.ListToolsAsync()).Select(t => t.Name).ToList();
                isTrue(names.Contains("status_check") && !names.Contains("status_header"), string.Join(",", names));
                var r = await Tool(c, "status_check", new());
                var drift = Sc(r).GetProperty("drift").EnumerateArray().Select(e => e.GetString()!).ToList();
                isTrue(Sc(r).GetProperty("line").GetInt32() == 5 && Sc(r).GetProperty("currentVersion").GetString() == "2.07", Txt(r));
                isTrue(drift.Count == 2 && drift[0].Contains("v2.19") && drift[0].Contains("v2.07") && drift[1].Contains("after the header's date 2020-01-01"), Txt(r));
                return 0;
            });
            isTrue(File.ReadAllBytes(Path.Combine(v, StatusName)).SequenceEqual(before), "status_check wrote nothing");
        });

        test("S2 status_header: dry run writes nothing; the real call changes one line, keeps BOM and CRLF byte for byte, and backs up", () =>
        {
            var oldLine = "*Last updated: 2020-01-01, at framework v2.19.*";
            var original = (byte[])[.. Bom, .. Encoding.UTF8.GetBytes(Status(oldLine, "\r\n"))];
            var v = VaultWith(fw, original);
            var path = Path.Combine(v, StatusName);
            McpTests.WithSession(v, async c =>
            {
                var dry = await Tool(c, "status_header", new() { ["dryRun"] = true });
                isTrue(Sc(dry).GetProperty("changed").GetBoolean() && Txt(dry).Contains("DRY RUN"), Txt(dry));
                isTrue(File.ReadAllBytes(path).SequenceEqual(original), "dry run wrote nothing");
                isTrue(!Directory.Exists(Path.Combine(v, ".aqtf", "backups", "status")), "dry run made no backup");

                var r = await Tool(c, "status_header", new());
                var newLine = $"*Last updated: {Today()}, at framework v2.07.*";
                isTrue(Sc(r).GetProperty("new").GetString() == newLine, Txt(r));
                byte[] expected = [.. Bom, .. Encoding.UTF8.GetBytes(Status(newLine, "\r\n"))];
                isTrue(File.ReadAllBytes(path).SequenceEqual(expected), "only the header line changed; BOM and CRLF kept");
                var backups = Directory.GetFiles(Path.Combine(v, ".aqtf", "backups", "status"));
                isTrue(backups.Length == 1 && File.ReadAllBytes(backups[0]).SequenceEqual(original), "backup is the original bytes");

                var check = await Tool(c, "status_check", new());
                isTrue(Sc(check).GetProperty("drift").GetArrayLength() == 0, Txt(check));
                var again = await Tool(c, "status_header", new());
                isTrue(!Sc(again).GetProperty("changed").GetBoolean() && Txt(again).Contains("No change"), Txt(again));
                isTrue(Directory.GetFiles(Path.Combine(v, ".aqtf", "backups", "status")).Length == 1, "no-op made no backup");
                return 0;
            }, write: true);
        });

        test("S3 status_header: explicit date and version; refusals leave the file alone", () =>
        {
            var original = Encoding.UTF8.GetBytes(Status("*Last updated: 2020-01-01, at framework v2.19.*"));
            var v = VaultWith(fw, original);
            var path = Path.Combine(v, StatusName);
            McpTests.WithSession(v, async c =>
            {
                foreach (var (args, needle) in new (Dictionary<string, object?>, string)[]
                {
                    (new() { ["date"] = "2999-01-01" }, "later than today"),
                    (new() { ["date"] = "19/12/2026" }, "YYYY-MM-DD"),
                    (new() { ["version"] = "2.19" }, "no framework v2.19"),
                    (new() { ["version"] = "latest" }, "must look like"),
                })
                {
                    var bad = await Tool(c, "status_header", args);
                    isTrue(bad.IsError == true && Txt(bad).Contains(needle), Txt(bad));
                }
                isTrue(File.ReadAllBytes(path).SequenceEqual(original), "refusals wrote nothing");
                var r = await Tool(c, "status_header", new() { ["date"] = "2021-02-03", ["version"] = "v2_07" });
                isTrue(Sc(r).GetProperty("new").GetString() == "*Last updated: 2021-02-03, at framework v2.07.*", Txt(r));
                return 0;
            }, write: true);
        });

        test("S4 a missing or repeated header line is refused", () =>
        {
            foreach (var (body, needle) in new[]
            {
                (Status("Last updated: 2020-01-01"), "has no line"),
                (Status("*Last updated: 2020-01-01, at framework v2.07.*\n*Last updated: 2020-01-02, at framework v2.07.*"), "2 'Last updated' lines"),
            })
            {
                var v = VaultWith(fw, Encoding.UTF8.GetBytes(body));
                McpTests.WithSession(v, async c =>
                {
                    foreach (var tool in new[] { "status_check", "status_header" })
                    {
                        var r = await Tool(c, tool, new());
                        isTrue(r.IsError == true && Txt(r).Contains(needle), tool + ": " + Txt(r));
                    }
                    return 0;
                }, write: true);
            }
            var none = McpTests.Vault(fw);
            McpTests.WithSession(none, async c =>
            {
                var r = await Tool(c, "status_check", new());
                isTrue(r.IsError == true && Txt(r).Contains("no STATUS document"), Txt(r));
                return 0;
            });
        });

        test("S5 a file changed behind the tool's back is restored from the backup", () =>
        {
            var original = Encoding.UTF8.GetBytes(Status("*Last updated: 2020-01-01, at framework v2.07.*"));
            var v = VaultWith(fw, original);
            var path = Path.Combine(v, StatusName);
            Task.Run(async () =>
            {
                await using var s = await McpTests.StartAsync(v, write: true);
                s.Host.Services.GetRequiredService<StatusService>().TestHookAfterWrite = p => File.AppendAllText(p, "tampered\n");
                var r = await Tool(s.Client, "status_header", new());
                isTrue(r.IsError == true, "verification failure is an error");
                return 0;
            }).GetAwaiter().GetResult();
            isTrue(File.ReadAllBytes(path).SequenceEqual(original), "restored to the original bytes");
        });
    }
}
