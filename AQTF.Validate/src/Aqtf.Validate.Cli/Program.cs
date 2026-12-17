using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aqtf.Validate;

// aqtf-validate BASELINE.md TARGET.md [--scope delta|full] [--absent TERM]... [--present TERM]... [--json] [--show N]
// aqtf-validate dump FILE.md            (every violation as JSON; used by the parity check against the Python oracle)
// Exit: 0 gate open, 2 at least one new failure, 1 usage or I/O error.

try { return Run(args); }
catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or KeyNotFoundException)
{
    Console.Error.WriteLine($"error: {ex.Message}");
    return 1;
}

static int Run(string[] args)
{
    Console.OutputEncoding = new UTF8Encoding(false);
    if (args.Length >= 1 && args[0] == "dump")
    {
        if (args.Length != 2) return Usage();
        WriteDump(new Analysis(ReadText(args[1])));
        return 0;
    }

    var positional = new List<string>();
    var absent = new List<string>();
    var present = new List<string>();
    string scope = "delta";
    var json = false;
    var show = 10;
    for (var i = 0; i < args.Length; i++)
    {
        switch (args[i])
        {
            case "--scope" when i + 1 < args.Length: scope = args[++i]; break;
            case "--absent" when i + 1 < args.Length: absent.Add(args[++i]); break;
            case "--present" when i + 1 < args.Length: present.Add(args[++i]); break;
            case "--show" when i + 1 < args.Length && int.TryParse(args[i + 1], out var n): show = n; i++; break;
            case "--json": json = true; break;
            default:
                if (args[i].StartsWith("--", StringComparison.Ordinal)) return Usage();
                positional.Add(args[i]);
                break;
        }
    }
    if (positional.Count != 2 || scope is not ("delta" or "full")) return Usage();

    var result = ValidationRunner.Run(ReadText(positional[0]), ReadText(positional[1]),
        new ValidationOptions(scope, absent, present, show), positional[0], positional[1]);
    if (json) Console.Out.WriteLine(result.ToJsonString());
    else Console.Out.WriteLine(ValidationReport.ToText(result));
    return result.GateOpen ? 0 : 2;
}

static int Usage()
{
    Console.Error.WriteLine("usage: aqtf-validate BASELINE.md TARGET.md [--scope delta|full] [--absent TERM]... [--present TERM]... [--json] [--show N]");
    Console.Error.WriteLine("       aqtf-validate dump FILE.md");
    return 1;
}

static string ReadText(string path) => File.ReadAllText(path, new UTF8Encoding(false));

// rel -> key -> { msg, line }, keys in ordinal order, so two implementations can be compared as plain JSON.
static void WriteDump(Analysis a)
{
    var root = new JsonObject();
    foreach (var rel in a.V.Keys.OrderBy(k => k, StringComparer.Ordinal))
    {
        var o = new JsonObject();
        foreach (var (k, v) in a.V[rel].OrderBy(kv => kv.Key, StringComparer.Ordinal))
            o[k] = new JsonObject { ["msg"] = v.Msg, ["line"] = v.Line };
        root[rel] = o;
    }
    Console.Out.WriteLine(root.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
}

internal static class ResultExtensions
{
    public static string ToJsonString(this ValidationResult r) =>
        ValidationReport.ToJson(r).ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
}
