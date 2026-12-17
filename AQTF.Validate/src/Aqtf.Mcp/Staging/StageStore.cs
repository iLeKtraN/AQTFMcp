using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Aqtf.Validate.Editing;

namespace Aqtf.Mcp.Staging;

public sealed class StageManifest
{
    public string Id { get; set; } = "";
    /// <summary>"open" or "promoted".</summary>
    public string State { get; set; } = "open";
    public string CreatedUtc { get; set; } = "";
    public string BaseFramework { get; set; } = "";
    public string BaseFrameworkSha { get; set; } = "";
    public string BaseVersion { get; set; } = "";
    public string? BaseChangelog { get; set; }
    public string? BaseChangelogSha { get; set; }
    public List<EditOp> Ops { get; set; } = new();
    public List<string> Acked { get; set; } = new();
    /// <summary>Set by bump_version: the version before and after.</summary>
    public string? BumpedFrom { get; set; }
    public string? BumpedTo { get; set; }
    /// <summary>Set by append_changelog: the sha256 of the appended entry text.</summary>
    public string? ChangelogEntrySha { get; set; }
    /// <summary>Set by promote: when, the new framework file name, and where the changelog backup went.</summary>
    public string? PromotedUtc { get; set; }
    public string? PromotedTo { get; set; }
    public string? BackupPath { get; set; }
}

/// <summary>An open stage: its folder, manifest and the paths of its files.</summary>
public sealed class StageInfo(string dir, StageManifest manifest)
{
    public string Dir { get; } = dir;
    public StageManifest M { get; } = manifest;
    public string Id => M.Id;
    public string Framework => Path.Combine(Dir, "framework.md");
    public string Changelog => Path.Combine(Dir, "changelog.md");
    public string BaseFramework => Path.Combine(Dir, "base", "framework.md");
    public string BaseChangelog => Path.Combine(Dir, "base", "changelog.md");
    public bool HasChangelog => M.BaseChangelog is not null;
    public string ManifestPath => Path.Combine(Dir, "manifest.json");
    public string LogPath => Path.Combine(Dir, "log.jsonl");
}

/// <summary>Locates stages without needing the service (the document store uses it to resolve the "stage" selectors).</summary>
public static class StagePaths
{
    public const string FolderName = ".aqtf";
    public static readonly Regex IdRe = new(@"^s-\d{4}$", RegexOptions.CultureInvariant);

    public static string StagesDir(string root) => Path.Combine(root, FolderName, "stages");

    public static string? FindOpenDir(string root)
    {
        var dir = StagesDir(root);
        if (!Directory.Exists(dir)) return null;
        foreach (var d in Directory.EnumerateDirectories(dir).OrderBy(x => x, StringComparer.Ordinal))
        {
            var mp = Path.Combine(d, "manifest.json");
            if (!File.Exists(mp)) continue;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllBytes(mp));
                if (doc.RootElement.TryGetProperty("state", out var st) && st.GetString() == "open") return d;
            }
            catch (JsonException) { }
        }
        return null;
    }
}

/// <summary>Reads and writes the stage folder: <c>.aqtf/stages/s-NNNN/</c> inside the vault root.</summary>
public sealed class StageStore(string root)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
    private static readonly UTF8Encoding Utf8 = new(false);

    public string Root { get; } = root;

    public static string Sha(string text) => Convert.ToHexString(SHA256.HashData(Utf8.GetBytes(text))).ToLowerInvariant();
    public static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    public StageInfo? Open()
    {
        var dir = StagePaths.FindOpenDir(Root);
        return dir is null ? null : Load(dir);
    }

    public StageInfo Load(string dir)
    {
        var m = JsonSerializer.Deserialize<StageManifest>(File.ReadAllText(Path.Combine(dir, "manifest.json"), Utf8), Json)
                ?? throw new InvalidDataException("Stage manifest is empty.");
        return new StageInfo(dir, m);
    }

    /// <summary>Ids only go up: a counter file survives discarded stages, so an id never names two different stages in the logs.</summary>
    private string NextId()
    {
        var dir = StagePaths.StagesDir(Root);
        var max = Directory.Exists(dir)
            ? Directory.EnumerateDirectories(dir).Select(Path.GetFileName).Where(n => n is not null && StagePaths.IdRe.IsMatch(n)).Select(n => int.Parse(n![2..])).DefaultIfEmpty(0).Max()
            : 0;
        var counter = Path.Combine(Root, StagePaths.FolderName, "last-stage-id");
        if (File.Exists(counter) && int.TryParse(File.ReadAllText(counter, Utf8).Trim(), out var last)) max = Math.Max(max, last);
        Directory.CreateDirectory(Path.GetDirectoryName(counter)!);
        WriteText(counter, (max + 1).ToString());
        return $"s-{max + 1:D4}";
    }

    /// <summary>Creates a stage from the live framework (and changelog, if there is one). Base files are byte copies; the working copies are LF text.</summary>
    public StageInfo Create(string frameworkPath, string baseVersion, string? changelogPath)
    {
        var id = NextId();
        var dir = Path.Combine(StagePaths.StagesDir(Root), id);
        Directory.CreateDirectory(Path.Combine(dir, "base"));
        var fwBytes = File.ReadAllBytes(frameworkPath);
        var m = new StageManifest
        {
            Id = id, CreatedUtc = DateTime.UtcNow.ToString("o"), BaseFramework = Path.GetFileName(frameworkPath), BaseFrameworkSha = Sha(fwBytes), BaseVersion = baseVersion,
        };
        var info = new StageInfo(dir, m);
        File.WriteAllBytes(info.BaseFramework, fwBytes);
        WriteText(info.Framework, Normalize(Utf8.GetString(fwBytes)));
        if (changelogPath is not null)
        {
            var clBytes = File.ReadAllBytes(changelogPath);
            m.BaseChangelog = Path.GetFileName(changelogPath);
            m.BaseChangelogSha = Sha(clBytes);
            File.WriteAllBytes(info.BaseChangelog, clBytes);
            WriteText(info.Changelog, Normalize(Utf8.GetString(clBytes)));
        }
        Save(info);
        Log(info, "create", new { baseFramework = m.BaseFramework, baseVersion });
        return info;
    }

    private static string Normalize(string s) => TextUtilNormalize(s.TrimStart('﻿'));
    private static string TextUtilNormalize(string s) => Aqtf.Validate.TextUtil.NormalizeNewlines(s);

    public static void WriteText(string path, string text)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, text, Utf8);
        File.Move(tmp, path, overwrite: true);
    }

    public static string ReadText(string path) => File.ReadAllText(path, Utf8);

    public void Save(StageInfo s) => WriteText(s.ManifestPath, JsonSerializer.Serialize(s.M, Json));

    public void Log(StageInfo s, string what, object data)
    {
        var line = JsonSerializer.Serialize(new { at = DateTime.UtcNow.ToString("o"), what, data }, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        File.AppendAllText(s.LogPath, line + "\n", Utf8);
    }

    /// <summary>Removes an open stage's folder. Only folders that are really open stages under .aqtf/stages are ever deleted.</summary>
    public void Discard(StageInfo s)
    {
        if (s.M.State != "open") throw new InvalidOperationException("Only an open stage can be discarded.");
        var full = Path.GetFullPath(s.Dir);
        var stages = Path.GetFullPath(StagePaths.StagesDir(Root)) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(stages, StringComparison.Ordinal) || !StagePaths.IdRe.IsMatch(Path.GetFileName(full)))
            throw new InvalidOperationException("Refusing to delete a folder that is not a stage.");
        Directory.Delete(full, recursive: true);
    }
}
