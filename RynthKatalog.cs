#:property PublishAot=false
// RynthAI metadatakatalog-generator (RynthCore + RynthSuite + RynthRemote).
//
// Kør:   dotnet run RynthKatalog.cs
//        dotnet run RynthKatalog.cs -- --core <sti> --suite <sti> --remote <sti> --out <mappe> --no-fetch
//
// Søsterkatalog til DreamWeave-kataloget (DwKatalog.cs). Der er ingen database her: "skemaet" er
// koden selv. Generatoren læser de tre repos og laver en søgbar side over projekter (csproj),
// typer, plugin-API'et (RynthCoreApiNative, med den version hvert felt kom i), plugin-events,
// interfaces mellem plugins, chatkommandoer, indstillinger, changelog og releases.
//
// Repos findes automatisk (--core/--suite/--remote, ellers søstermapper, ellers .\repos\<navn>).
// Findes de ikke, klones de med git ind i .\repos\ (offentlige GitHub-repos, kun læsning).
// Kloner som generatoren selv har lavet i .\repos\, opdateres med "git pull --ff-only" ved hver
// kørsel. Dine egne kloner andre steder rører den aldrig; dem læser den kun.
//
// Skriver index.html (dansk), index.en.html (engelsk) og katalog-data.json til output-mappen.
// Ved næste kørsel sammenlignes med den forrige katalog-data.json ("Ændringer siden sidst").
// Ingen NuGet-pakker. Kræver .NET 10 SDK og git på PATH.

using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;

Console.OutputEncoding = new UTF8Encoding(false);
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

// ---------------------------------------------------------------- argumenter
var scriptDir = AppContext.GetData("EntryPointFileDirectoryPath") as string ?? Directory.GetCurrentDirectory();
var argPaths = new Dictionary<string, string>();
string? outDir = null, templatePath = null;
bool noFetch = false;
for (int i = 0; i < args.Length; i++)
{
    string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} mangler en værdi");
    switch (args[i])
    {
        case "--core": argPaths["core"] = Next(); break;
        case "--suite": argPaths["suite"] = Next(); break;
        case "--remote": argPaths["remote"] = Next(); break;
        case "--out": outDir = Next(); break;
        case "--template": templatePath = Next(); break;
        case "--no-fetch": noFetch = true; break;
        default: Console.Error.WriteLine($"Ukendt argument: {args[i]}"); return 2;
    }
}
outDir ??= scriptDir;
templatePath ??= Path.Combine(scriptDir, "katalog-template.html");

var repoDefs = new[]
{
    new RepoDef("core", "RynthCore", "https://github.com/tombohar/RynthCore", "RynthCore.sln"),
    new RepoDef("suite", "RynthSuite", "https://github.com/tombohar/RynthSuite", "RynthSuite.slnx"),
    new RepoDef("remote", "RynthRemote", "https://github.com/tombohar/RynthRemote", "src/RynthRemote"),
};

// ---------------------------------------------------------------- find / hent repos
var ownClones = Path.GetFullPath(Path.Combine(scriptDir, "repos"));
var repoRoots = new Dictionary<string, string>();
foreach (var d in repoDefs)
{
    string? root = null;
    if (argPaths.TryGetValue(d.Key, out var given))
    {
        root = Path.GetFullPath(given);
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException($"--{d.Key} {root} findes ikke.");
    }
    else
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var cands = new[]
        {
            Path.Combine(ownClones, d.Name),
            Path.Combine(scriptDir, "..", d.Name), Path.Combine(scriptDir, "..", "..", d.Name),
            Path.Combine(scriptDir, "..", "..", "..", d.Name),
            Path.Combine(home, "source", "repos", d.Name), Path.Combine(home, "source", d.Name),
            Path.Combine(home, "Documents", "GitHub", d.Name),
        };
        root = cands.Select(Path.GetFullPath).FirstOrDefault(p => Exists(Path.Combine(p, d.Marker)));
    }
    if (root == null)
    {
        if (noFetch) throw new DirectoryNotFoundException($"Fandt ikke {d.Name}. Angiv --{d.Key} <sti> eller kør uden --no-fetch.");
        root = Path.Combine(ownClones, d.Name);
        Console.WriteLine($"Kloner {d.Url} -> {root} ...");
        Directory.CreateDirectory(ownClones);
        RunGit(ownClones, true, "clone", "--quiet", d.Url, d.Name);
    }
    else if (!noFetch && root.StartsWith(ownClones, StringComparison.OrdinalIgnoreCase))
    {
        Console.Write($"Opdaterer {d.Name} (git pull --ff-only) ... ");
        var o = RunGit(root, false, "pull", "--ff-only", "--quiet");
        Console.WriteLine(o == null ? "kunne ikke (fortsætter med det der er)" : "ok");
    }
    repoRoots[d.Key] = root;
    Console.WriteLine($"{d.Name,-12} {root}");
}
Console.WriteLine($"Output:      {outDir}");

static bool Exists(string p) => File.Exists(p) || Directory.Exists(p);

// ---------------------------------------------------------------- scan
var allFiles = new List<SrcFile>();
var components = new List<Comp>();
var repoJson = new JsonArray();
var gitByRepo = new Dictionary<string, GitInfo>();
foreach (var d in repoDefs)
{
    var root = repoRoots[d.Key];
    var git = ReadGit(root, d.Url);
    gitByRepo[d.Key] = git;
    var files = EnumerateRepo(root).Select(f => new SrcFile(d.Key, root, f)).ToList();
    allFiles.AddRange(files);
    var comps = BuildComponents(d, root, files);
    components.AddRange(comps);
    Console.WriteLine($"{d.Name}: {files.Count} filer, {comps.Count} komponenter, {git.CommitCount} commits, HEAD {git.Short}");
}
var compByKey = components.ToDictionary(c => c.Key);
foreach (var f in allFiles) f.Comp = OwnerOf(f, components);

// csproj-detaljer (kræver at alle komponenter findes, pga. referencer på tværs af repos)
foreach (var c in components.Where(c => c.Csproj != null)) ReadCsproj(c, components, repoRoots, repoDefs);

// typer, LOC, mapper
foreach (var c in components)
{
    var mine = allFiles.Where(f => f.Comp == c).ToList();
    c.FileCount = mine.Count;
    foreach (var f in mine)
    {
        c.ExtCounts[f.Ext] = c.ExtCounts.GetValueOrDefault(f.Ext) + 1;
        if (f.IsText) c.Loc += f.Lines.Count(l => l.Trim().Length > 0);
    }
    foreach (var f in mine.Where(f => f.Ext == ".cs")) ParseTypes(c, f);
    if (mine.Count >= 25)
    {
        foreach (var g in mine.GroupBy(f => SubFolder(c, f)))
            c.Folders.Add((g.Key, g.Count(), g.Where(f => f.IsText).Sum(f => f.Lines.Count(l => l.Trim().Length > 0))));
    }
    c.Docs.AddRange(mine.Where(f => f.Ext == ".md").Select(f => f.Rel));
}

// README-træer ("├── src/X   tekst") som beskrivelser
foreach (var d in repoDefs)
{
    var readme = Path.Combine(repoRoots[d.Key], "README.md");
    if (!File.Exists(readme)) continue;
    foreach (var (path, text) in ReadmeTree(File.ReadAllLines(readme)))
    {
        var c = components.FirstOrDefault(c => c.Repo == d.Key && c.Dir.Equals(path.TrimEnd('/'), StringComparison.OrdinalIgnoreCase));
        if (c != null && string.IsNullOrEmpty(c.Description)) c.Description = text;
    }
}
foreach (var c in components.Where(c => string.IsNullOrEmpty(c.Description)))
{
    var rd = allFiles.FirstOrDefault(f => f.Comp == c && Path.GetFileName(f.Rel).Equals("README.md", StringComparison.OrdinalIgnoreCase) && Path.GetDirectoryName(f.Rel)!.Replace('\\', '/') == c.Dir);
    if (rd != null) c.Description = FirstParagraph(rd.Lines);
    if (string.IsNullOrEmpty(c.Description))
    {
        var last = c.Short.Split('.', '/').Last();
        var main = allFiles.Where(f => f.Comp == c && f.Ext == ".cs" && f.Rel.Count(ch => ch == '/') == c.Dir.Count(ch => ch == '/') + 1)
            .FirstOrDefault(f => Path.GetFileNameWithoutExtension(f.Rel) is var n && (n.Contains(last, StringComparison.OrdinalIgnoreCase) || n is "Program" || n.EndsWith("Plugin")));
        c.Description = HeaderComment(main);
    }
}

// ---------------------------------------------------------------- plugin-API
var coreRoot = repoRoots["core"];
var api = ReadApi(coreRoot);
var (hostMap, hostGuarded) = ReadHostWrappers(Path.Combine(coreRoot, "src", "RynthCore.PluginSdk", "RynthCoreHost.cs"));
var hostUseRx = new Regex(@"\b(?:_host|Host|host)\??\.([A-Z]\w+)\b", RegexOptions.Compiled);
foreach (var c in components.Where(c => !c.Name.EndsWith("PluginSdk")))
{
    foreach (var f in allFiles.Where(f => f.Comp == c && f.Ext == ".cs"))
        foreach (Match m in hostUseRx.Matches(f.Text))
        {
            if (!hostMap.TryGetValue(m.Groups[1].Value, out var fields)) continue;
            bool isHas = m.Groups[1].Value.StartsWith("Has");
            foreach (var fld in fields)
            {
                var u = c.ApiUse.TryGetValue(fld, out var x) ? x : (c.ApiUse[fld] = new ApiUse());
                if (isHas) u.Checks++; else { u.Calls++; if (hostGuarded.Contains(m.Groups[1].Value)) u.Guarded++; u.Files.Add(f.Rel); }
            }
        }
}
foreach (var a in api.Fields)
    a.UsedBy = components.Where(c => c.ApiUse.TryGetValue(a.Name, out var u) && u.Calls > 0).Select(c => c.Key).ToList();

// ---------------------------------------------------------------- events (RynthPluginBase)
var events = ReadEvents(Path.Combine(coreRoot, "src", "RynthCore.PluginCore", "RynthPluginBase.cs"));
var overrideRx = new Regex(@"\boverride\s+[\w?<>]+\s+(\w+)\s*\(", RegexOptions.Compiled);
foreach (var c in components)
    foreach (var f in allFiles.Where(f => f.Comp == c && f.Ext == ".cs"))
        foreach (Match m in overrideRx.Matches(f.Text))
            if (events.Any(e => e.Name == m.Groups[1].Value)) c.Events.Add(m.Groups[1].Value);

// ---------------------------------------------------------------- interfaces mellem plugins
var interfaces = ReadInterfaces(allFiles, components);

// ---------------------------------------------------------------- kommandoer
var commands = ReadCommands(allFiles, components);

// ---------------------------------------------------------------- indstillinger
var settings = ReadSettings(allFiles);

// ---------------------------------------------------------------- changelog + releases
var changelog = ReadChangelog(repoDefs, repoRoots, components);
var releases = new JsonArray();
foreach (var d in repoDefs)
{
    var commits = ReadCommits(repoRoots[d.Key]);
    foreach (var cm in commits)
    {
        var touched = cm.Files.Select(p => OwnerOfPath(d.Key, p, components)).Where(x => x != null).Distinct().ToList();
        foreach (var c in touched) c!.Commits.Add(cm);
        var rel = Regex.Match(cm.Subject, @"(?:release|source feed to)\s+(\S+)", RegexOptions.IgnoreCase);
        if (rel.Success)
            releases.Add(new JsonObject
            {
                ["repo"] = d.Key, ["version"] = rel.Success ? rel.Groups[1].Value : null, ["commit"] = cm.Hash, ["short"] = cm.Short,
                ["date"] = cm.Date, ["subject"] = cm.Subject, ["files"] = cm.Files.Count,
                ["comps"] = new JsonArray(touched.Select(t => (JsonNode)t!.Key).ToArray()),
            });
    }
}

// ---------------------------------------------------------------- saml
var compsJson = new JsonArray();
foreach (var c in components.OrderBy(c => c.Repo).ThenBy(c => c.Kind).ThenBy(c => c.Name))
{
    var refBy = components.Where(o => o.ProjectRefs.Contains(c.Key)).Select(o => o.Key).ToList();
    var linkedBy = components.Where(o => o.Linked.Any(l => l.Comp == c.Key)).Select(o => o.Key).Distinct().ToList();
    var depBy = components.Where(o => o.PluginDeps.Any(p => p.Name == c.PluginName && c.PluginName != null)).Select(o => o.Key).ToList();
    var o = new JsonObject
    {
        ["key"] = c.Key, ["repo"] = c.Repo, ["name"] = c.Name, ["short"] = c.Short, ["dir"] = c.Dir, ["csproj"] = c.Csproj, ["kind"] = c.Kind,
        ["desc"] = c.Description, ["tfm"] = c.Tfm, ["output"] = c.OutputType, ["aot"] = c.Aot, ["rid"] = c.Rid,
        ["files"] = c.FileCount, ["loc"] = c.Loc,
        ["exts"] = new JsonObject(c.ExtCounts.OrderByDescending(e => e.Value).Select(e => KeyValuePair.Create(e.Key, (JsonNode?)e.Value))),
        ["refs"] = new JsonArray(c.ProjectRefs.Select(r => (JsonNode)r).ToArray()),
        ["extRefs"] = new JsonArray(c.ExternalRefs.Select(r => (JsonNode)r).ToArray()),
        ["refBy"] = new JsonArray(refBy.Select(r => (JsonNode)r).ToArray()),
        ["packages"] = new JsonArray(c.Packages.Select(p => (JsonNode)new JsonArray(p.Id, p.Version)).ToArray()),
        ["linked"] = new JsonArray(c.Linked.Select(l => (JsonNode)new JsonArray(l.Path, l.Comp)).ToArray()),
        ["linkedBy"] = new JsonArray(linkedBy.Select(r => (JsonNode)r).ToArray()),
        ["folders"] = new JsonArray(c.Folders.OrderByDescending(f => f.Loc).Select(f => (JsonNode)new JsonArray(f.Path, f.Files, f.Loc)).ToArray()),
        ["docs"] = new JsonArray(c.Docs.OrderBy(x => x).Select(x => (JsonNode)x).ToArray()),
        ["types"] = new JsonArray(c.Types.Values.OrderBy(t => t.Name).Select(t => (JsonNode)new JsonArray(t.Name, t.Kind, t.File, t.Line, t.Parts)).ToArray()),
        ["events"] = new JsonArray(c.Events.OrderBy(x => x).Select(x => (JsonNode)x).ToArray()),
        ["api"] = new JsonArray(c.ApiUse.OrderBy(x => x.Key).Select(x => (JsonNode)new JsonArray(x.Key, x.Value.Calls, x.Value.Checks, x.Value.Guarded)).ToArray()),
        ["commits"] = new JsonArray(c.Commits.Take(25).Select(cm => (JsonNode)new JsonArray(cm.Short, cm.Date, cm.Subject, cm.Hash)).ToArray()),
        ["commitCount"] = c.Commits.Count,
        ["firstDate"] = c.Commits.LastOrDefault()?.Date, ["lastDate"] = c.Commits.FirstOrDefault()?.Date,
    };
    if (c.PluginName != null)
        o["plugin"] = new JsonObject
        {
            ["name"] = c.PluginName, ["minEngineApi"] = c.MinEngineApi,
            ["deps"] = new JsonArray(c.PluginDeps.Select(p => (JsonNode)new JsonArray(p.Name, p.Optional)).ToArray()),
            ["depBy"] = new JsonArray(depBy.Select(r => (JsonNode)r).ToArray()),
        };
    compsJson.Add(o);
}

var data = new JsonObject
{
    ["generated"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
    ["generatedUtc"] = DateTime.UtcNow.ToString("o"),
    ["repos"] = new JsonArray(repoDefs.Select(d => (JsonNode)new JsonObject
    {
        ["key"] = d.Key, ["name"] = d.Name, ["url"] = gitByRepo[d.Key].Url, ["branch"] = gitByRepo[d.Key].Branch,
        ["commit"] = gitByRepo[d.Key].Commit, ["short"] = gitByRepo[d.Key].Short, ["date"] = gitByRepo[d.Key].Date,
        ["subject"] = gitByRepo[d.Key].Subject, ["commits"] = gitByRepo[d.Key].CommitCount, ["firstDate"] = gitByRepo[d.Key].FirstDate,
        ["files"] = allFiles.Count(f => f.Repo == d.Key),
    }).ToArray()),
    ["components"] = compsJson,
    ["api"] = new JsonObject
    {
        ["current"] = api.Current, ["baseline"] = api.Baseline, ["sdkTargets"] = api.SdkTargetsVersion,
        ["fields"] = new JsonArray(api.Fields.Select(a => (JsonNode)new JsonObject
        {
            ["n"] = a.Name, ["v"] = a.Version, ["i"] = a.Index, ["sig"] = a.Sig, ["note"] = a.Note,
            ["host"] = new JsonArray(hostMap.Where(h => h.Value.Contains(a.Name)).Select(h => (JsonNode)new JsonArray(h.Key, hostGuarded.Contains(h.Key))).OrderBy(x => x![0]!.ToString()).ToArray()),
            ["usedBy"] = new JsonArray(a.UsedBy.Select(u => (JsonNode)u).ToArray()),
        }).ToArray()),
        ["notes"] = new JsonArray(api.VersionNotes.Select(v => (JsonNode)new JsonArray(v.V, v.Text)).ToArray()),
    },
    ["events"] = new JsonArray(events.Select(e => (JsonNode)new JsonObject
    {
        ["n"] = e.Name, ["sig"] = e.Sig, ["doc"] = e.Doc,
        ["by"] = new JsonArray(components.Where(c => c.Events.Contains(e.Name)).Select(c => (JsonNode)c.Key).ToArray()),
    }).ToArray()),
    ["interfaces"] = interfaces,
    ["commands"] = commands,
    ["settings"] = settings,
    ["changelog"] = changelog,
    ["releases"] = new JsonArray(releases.OrderByDescending(r => (string)r!["date"]!).Select(r => r!.DeepClone()).ToArray()),
};

Directory.CreateDirectory(outDir);
var jsonPath = Path.Combine(outDir, "katalog-data.json");
JsonObject? previous = null;
if (File.Exists(jsonPath))
{
    try { previous = JsonNode.Parse(File.ReadAllText(jsonPath)) as JsonObject; } catch { previous = null; }
}
data["changes"] = Diff(previous, data);
data["history"] = History(previous, data);

var jsonText = data.ToJsonString(new JsonSerializerOptions { WriteIndented = false });
File.WriteAllText(jsonPath, jsonText, new UTF8Encoding(false));
if (previous != null) File.WriteAllText(Path.Combine(outDir, "katalog-data.forrige.json"), previous.ToJsonString(), new UTF8Encoding(false));

// Én skabelon, to sprog: pladsholderne erstattes, og LANG sættes til "da" eller "en".
const string DataMarker = "/*__KATALOG_DATA__*/null";
const string LangMarker = "/*__LANG__*/\"da\"";
var template = File.ReadAllText(templatePath);
if (!template.Contains(DataMarker) || !template.Contains(LangMarker)) throw new InvalidDataException($"{Path.GetFileName(templatePath)} mangler pladsholderne.");
var safeJson = jsonText.Replace("</", "<\\/");
foreach (var (lang, outName) in new[] { ("da", "index.html"), ("en", "index.en.html") })
{
    var html = template.Replace(LangMarker, $"\"{lang}\"").Replace(DataMarker, safeJson);
    if (lang == "en") html = html.Replace("<html lang=\"da\">", "<html lang=\"en\">");
    File.WriteAllText(Path.Combine(outDir, outName), html, new UTF8Encoding(false));
    Console.WriteLine($"Skrev {Path.Combine(outDir, outName)}");
}

var ch = data["changes"]!;
Console.WriteLine($"{components.Count} komponenter, {components.Sum(c => c.Types.Count)} typer, API v{api.Current} ({api.Fields.Count} felter), {interfaces.Count} plugin-interfaces, {commands.Count} kommandorødder, {settings.Count} indstillingsklasser.");
Console.WriteLine(previous == null ? "Første kørsel - ingen sammenligning." :
    $"Siden sidst: {ch["newComponents"]!.AsArray().Count} nye komponenter, {ch["newTypes"]!.AsArray().Count} nye typer, {ch["newApi"]!.AsArray().Count} nye API-felter, {ch["newCommands"]!.AsArray().Count} nye kommandoer, {ch["newSettings"]!.AsArray().Count} nye indstillinger, {ch["newChangelog"]!.AsArray().Count} nye changelog-noter.");
return 0;

// =====================================================================================
// Hjælpefunktioner
// =====================================================================================

static string? RunGit(string dir, bool mustWork, params string[] a)
{
    try
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = dir, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, StandardOutputEncoding = Encoding.UTF8 };
        foreach (var x in a) psi.ArgumentList.Add(x);
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        p.WaitForExit();
        if (p.ExitCode != 0)
        {
            if (mustWork) throw new InvalidOperationException($"git {string.Join(' ', a)} fejlede: {stderr.Result.Trim()}");
            return null;
        }
        return stdout.Result;
    }
    catch (System.ComponentModel.Win32Exception)
    {
        if (mustWork) throw new InvalidOperationException("git blev ikke fundet på PATH. Installér Git for Windows, eller angiv repo-stierne med --core/--suite/--remote.");
        return null;
    }
}

static GitInfo ReadGit(string root, string fallbackUrl)
{
    var log = RunGit(root, false, "log", "-1", "--format=%H%x1f%h%x1f%cs%x1f%s");
    var branch = RunGit(root, false, "rev-parse", "--abbrev-ref", "HEAD")?.Trim() ?? "?";
    var count = int.TryParse(RunGit(root, false, "rev-list", "--count", "HEAD")?.Trim(), out var n) ? n : 0;
    var first = RunGit(root, false, "log", "--reverse", "--format=%cs")?.Split('\n').FirstOrDefault()?.Trim();
    var url = RunGit(root, false, "remote", "get-url", "origin")?.Trim() ?? "";
    url = Regex.Replace(url, @"^git@github\.com:", "https://github.com/");
    url = Regex.Replace(url, @"\.git$", "");
    if (!url.StartsWith("https://github.com/")) url = fallbackUrl; // links skal pege på GitHub
    var p = (log ?? "").Trim().Split('\x1f');
    return new GitInfo(branch, p.ElementAtOrDefault(0) ?? "", p.ElementAtOrDefault(1) ?? "?", p.ElementAtOrDefault(2) ?? "", p.ElementAtOrDefault(3) ?? "", count, first ?? "", url);
}

static List<Commit> ReadCommits(string root)
{
    var res = new List<Commit>();
    var txt = RunGit(root, false, "log", "--no-renames", "--format=\x1e%H\x1f%h\x1f%cs\x1f%s", "--name-only");
    if (txt == null) return res;
    foreach (var block in txt.Split('\x1e', StringSplitOptions.RemoveEmptyEntries))
    {
        var lines = block.Split('\n');
        var h = lines[0].Split('\x1f');
        if (h.Length < 4) continue;
        res.Add(new Commit(h[0], h[1], h[2], h[3], lines.Skip(1).Select(l => l.Trim()).Where(l => l.Length > 0).ToList()));
    }
    return res; // nyeste først
}

static IEnumerable<string> EnumerateRepo(string root)
{
    var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".git", "bin", "obj", ".vs", "node_modules", ".dotnet-home", "packages", "repos", "publish", "artifacts" };
    var stack = new Stack<string>(); stack.Push(root);
    while (stack.Count > 0)
    {
        var dir = stack.Pop();
        IEnumerable<string> subs, files;
        try { subs = Directory.GetDirectories(dir); files = Directory.GetFiles(dir); } catch { continue; }
        foreach (var s in subs) if (!skip.Contains(Path.GetFileName(s))) stack.Push(s);
        foreach (var f in files) yield return f;
    }
}

static List<Comp> BuildComponents(RepoDef d, string root, List<SrcFile> files)
{
    var comps = new List<Comp>();
    foreach (var f in files.Where(f => f.Ext == ".csproj"))
    {
        var dir = Path.GetDirectoryName(f.Rel)!.Replace('\\', '/');
        var name = Path.GetFileNameWithoutExtension(f.Rel);
        comps.Add(new Comp(d.Key, name, dir, f.Rel, Kind(d.Key, dir, name)));
    }
    // Kildemapper uden csproj (linket kildekode, native C, scripts): én pseudo-komponent pr. mappe på andet niveau.
    var srcExt = new HashSet<string> { ".cs", ".c", ".h", ".cpp", ".lua", ".py", ".ps1" };
    foreach (var f in files.Where(f => srcExt.Contains(f.Ext)))
    {
        if (comps.Any(c => c.Csproj != null && IsUnder(f.Rel, c.Dir))) continue;
        var parts = f.Rel.Split('/');
        if (parts.Length < 2) continue;
        var dir = parts.Length >= 3 ? parts[0] + "/" + parts[1] : parts[0];
        if (comps.Any(c => c.Dir == dir)) continue;
        comps.Add(new Comp(d.Key, dir, dir, null, Kind(d.Key, dir, dir)));
    }
    return comps;
}

static bool IsUnder(string rel, string dir) => dir.Length == 0 || rel.StartsWith(dir + "/", StringComparison.OrdinalIgnoreCase);

static string Kind(string repo, string dir, string name)
{
    var top = dir.Split('/')[0].ToLowerInvariant();
    var n = name.ToLowerInvariant();
    if (repo == "remote") return top == "src" ? "app" : "build";
    if (top is "spikes") return "spike";
    if (top is "native") return "native";
    if (top is "runtime-patches" or "installer" or "scripts" or "gametests") return "build";
    if (n.EndsWith("tests") || n.EndsWith(".tests") || n.EndsWith("test") || n.EndsWith("proof") || n.EndsWith("check") || n.EndsWith("bench") || n.Contains("testclient")) return "test";
    if (top is "tools") return "tool";
    if (dir.EndsWith("/Shared", StringComparison.OrdinalIgnoreCase) || top is "shared") return "shared";
    if (top is "plugins") return "plugin";
    if (top is "src") return "core";
    return "other";
}

static Comp? OwnerOf(SrcFile f, List<Comp> comps) => OwnerOfPath(f.Repo, f.Rel, comps);
static Comp? OwnerOfPath(string repo, string rel, List<Comp> comps) =>
    comps.Where(c => c.Repo == repo && IsUnder(rel, c.Dir)).OrderByDescending(c => c.Dir.Length).FirstOrDefault();

static string SubFolder(Comp c, SrcFile f)
{
    var rest = f.Rel.Substring(c.Dir.Length).TrimStart('/');
    var i = rest.IndexOf('/');
    return i < 0 ? "(rod)" : rest.Substring(0, i);
}

static void ReadCsproj(Comp c, List<Comp> comps, Dictionary<string, string> roots, RepoDef[] defs)
{
    var full = Path.Combine(roots[c.Repo], c.Csproj!);
    XDocument doc;
    try { doc = XDocument.Load(full); } catch { return; }
    string? P(string n) => doc.Descendants().FirstOrDefault(e => e.Name.LocalName == n)?.Value.Trim();
    c.Tfm = P("TargetFramework") ?? P("TargetFrameworks");
    c.OutputType = P("OutputType");
    c.Aot = string.Equals(P("PublishAot"), "true", StringComparison.OrdinalIgnoreCase);
    c.Rid = P("RuntimeIdentifier");
    var desc = P("RynthPluginDescription") ?? P("Description");
    if (!string.IsNullOrWhiteSpace(desc)) c.Description = desc;
    var min = P("RynthPluginMinEngineApi");
    if (min != null || c.Kind == "plugin")
    {
        c.PluginName = P("RynthPluginName") ?? Regex.Replace(P("AssemblyName") ?? c.Name, @"^RynthCore\.Plugin\.", "");
        c.MinEngineApi = uint.TryParse(min, out var m) ? m : null;
    }
    var baseDir = Path.GetDirectoryName(full)!;
    foreach (var e in doc.Descendants())
    {
        var inc = e.Attribute("Include")?.Value;
        if (inc == null) continue;
        switch (e.Name.LocalName)
        {
            case "ProjectReference":
                var target = ResolveRef(baseDir, inc, roots, defs);
                var tc = target == null ? null : comps.FirstOrDefault(x => x.Csproj != null && Path.GetFullPath(Path.Combine(roots[x.Repo], x.Csproj)).Equals(target, StringComparison.OrdinalIgnoreCase));
                if (tc != null) c.ProjectRefs.Add(tc.Key); else c.ExternalRefs.Add(Path.GetFileNameWithoutExtension(inc.Replace('\\', '/')));
                break;
            case "PackageReference":
                c.Packages.Add((inc, e.Attribute("Version")?.Value ?? e.Elements().FirstOrDefault(x => x.Name.LocalName == "Version")?.Value ?? ""));
                break;
            case "RynthPluginDependency":
                c.PluginDeps.Add((inc, string.Equals(e.Attribute("Optional")?.Value, "true", StringComparison.OrdinalIgnoreCase)));
                break;
            case "Compile" when e.Attribute("Link") != null:
                var lp = ResolveRef(baseDir, inc, roots, defs);
                if (lp == null) break;
                foreach (var (key, r) in roots)
                    if (lp.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    {
                        var rel = Path.GetRelativePath(r, lp).Replace('\\', '/');
                        var owner = OwnerOfPath(key, rel, comps);
                        if (owner != null && owner != c) c.Linked.Add((rel, owner.Key));
                    }
                break;
        }
    }
}

// En sti i en csproj er relativ og bruger '\'. Den kan pege ind i et andet repo (..\..\..\RynthCore\...),
// som måske ligger et andet sted på denne maskine: så findes repo-navnet i stien og stien bygges om.
static string? ResolveRef(string baseDir, string inc, Dictionary<string, string> roots, RepoDef[] defs)
{
    var p = Path.GetFullPath(Path.Combine(baseDir, inc.Replace('\\', Path.DirectorySeparatorChar)));
    if (File.Exists(p)) return p;
    var segs = inc.Replace('\\', '/').Split('/');
    for (int i = 0; i < segs.Length; i++)
    {
        var d = defs.FirstOrDefault(x => x.Name.Equals(segs[i], StringComparison.OrdinalIgnoreCase));
        if (d == null) continue;
        var q = Path.GetFullPath(Path.Combine(new[] { roots[d.Key] }.Concat(segs.Skip(i + 1)).ToArray()));
        if (File.Exists(q)) return q;
    }
    return null;
}


static void ParseTypes(Comp c, SrcFile f)
{
    for (int i = 0; i < f.Lines.Length; i++)
    {
        var l = f.Lines[i];
        if (l.TrimStart().StartsWith("//")) continue;
        var m = Rx.TypeRx.Match(l);
        if (!m.Success) continue;
        var kind = Regex.Replace(m.Groups[1].Value, @"\s+", " ");
        var name = m.Groups[2].Value;
        if (c.Types.TryGetValue(name, out var t)) t.Parts++;
        else c.Types[name] = new TypeInfo(name, kind, f.Rel, i + 1) { Parts = 1 };
    }
}

static IEnumerable<(string Path, string Text)> ReadmeTree(string[] lines)
{
    string? cur = null; var sb = new StringBuilder();
    foreach (var raw in lines)
    {
        var m = Regex.Match(raw, @"[├└]──\s+(\S+)\s+(.*)$");
        if (m.Success)
        {
            if (cur != null) yield return (cur, sb.ToString().Trim());
            cur = m.Groups[1].Value; sb.Clear().Append(m.Groups[2].Value);
            continue;
        }
        var cont = Regex.Match(raw, @"^[│\s]{10,}(\S.*)$");
        if (cur != null && cont.Success) { sb.Append(' ').Append(cont.Groups[1].Value.Trim()); continue; }
        if (cur != null) { yield return (cur, sb.ToString().Trim()); cur = null; sb.Clear(); }
    }
    if (cur != null) yield return (cur, sb.ToString().Trim());
}

static string FirstParagraph(string[] lines)
{
    var sb = new StringBuilder();
    foreach (var l in lines.SkipWhile(l => l.Trim().Length == 0 || l.StartsWith("#")))
    {
        if (l.Trim().Length == 0) { if (sb.Length > 0) break; else continue; }
        if (l.StartsWith("#")) break;
        sb.Append(l.Trim()).Append(' ');
    }
    var s = sb.ToString().Trim();
    return s.Length > 400 ? s[..400] + " …" : s;
}

// Første kommentarblok i en .cs-fil (efter "//  Projekt - sti"-linjen), som kort beskrivelse.
static string HeaderComment(SrcFile? f)
{
    if (f == null) return "";
    var sb = new StringBuilder();
    foreach (var l in f.Lines)
    {
        var t = l.Trim();
        if (!t.StartsWith("//")) { if (sb.Length > 0 || t.Length > 0) break; continue; }
        t = t.TrimStart('/').Trim();
        if (t.Length == 0 || Regex.IsMatch(t, @"^=+$") || Regex.IsMatch(t, @"\.cs$")) continue;
        sb.Append(t).Append(' ');
    }
    var s = sb.ToString().Trim();
    return s.Length > 400 ? s[..400] + " …" : s;
}

static ApiInfo ReadApi(string coreRoot)
{
    var res = new ApiInfo();
    var file = Path.Combine(coreRoot, "src", "RynthCore.PluginSdk", "RynthCoreApiNative.cs");
    if (File.Exists(file))
    {
        int? cur = null; string? group = null; int idx = 0;
        foreach (var l in File.ReadAllLines(file))
        {
            var t = l.Trim();
            if (t.StartsWith("//"))
            {
                var c = t.TrimStart('/').Trim();
                var vm = Regex.Match(c, @"\bv(\d+)\b");
                if (vm.Success) { cur = int.Parse(vm.Groups[1].Value); group = Regex.Replace(c, @"^v\d+\+?:?\s*", ""); }
                continue;
            }
            var fm = Regex.Match(t, @"^public\s+(\w+)\s+(\w+);\s*(?://\s*(.*))?$");
            if (!fm.Success) continue;
            var name = fm.Groups[2].Value;
            var comment = fm.Groups[3].Value.Trim();
            int? v = cur; string? note = group, sig = null;
            var tv = Regex.Match(comment, @"^v(\d+):?\s*(.*)$");
            if (tv.Success) { v = int.Parse(tv.Groups[1].Value); cur = v; note = tv.Groups[2].Value; }
            else if (comment.Length > 0) sig = comment;
            if (!name.EndsWith("Fn")) { idx++; continue; } // Version, ImGuiContext, D3DDevice, GameHwnd
            res.Fields.Add(new ApiField(name[..^2], v, idx++, sig, note));
        }
    }
    var ver = Path.Combine(coreRoot, "src", "RynthCore.Engine", "Plugins", "PluginContractVersion.cs");
    if (File.Exists(ver))
    {
        var lines = File.ReadAllLines(ver);
        var m = lines.Select(l => Regex.Match(l, @"const\s+uint\s+Current\s*=\s*(\d+)")).FirstOrDefault(x => x.Success);
        if (m != null) res.Current = int.Parse(m.Groups[1].Value);
        int? v = null; var sb = new StringBuilder();
        void Flush() { if (v != null) res.VersionNotes.Add((v.Value, sb.ToString().Trim())); v = null; sb.Clear(); }
        foreach (var l in lines)
        {
            var t = l.Trim();
            var head = Regex.Match(t, @"^//\s*v(\d+):\s*(.*)$");
            if (head.Success) { Flush(); v = int.Parse(head.Groups[1].Value); sb.Append(head.Groups[2].Value); continue; }
            if (v != null && t.StartsWith("//") && !t.StartsWith("///")) { sb.Append(' ').Append(t.TrimStart('/').Trim()); continue; }
            Flush();
        }
        Flush();
    }
    var host = Path.Combine(coreRoot, "src", "RynthCore.PluginSdk", "RynthCoreHost.cs");
    if (File.Exists(host))
    {
        var bm = Regex.Match(File.ReadAllText(host), @"BaselineApiVersion\s*=\s*(\d+)");
        if (bm.Success) res.Baseline = int.Parse(bm.Groups[1].Value);
    }
    var targets = Path.Combine(coreRoot, "src", "RynthCore.PluginSdk", "build", "RynthCore.PluginSdk.targets");
    if (File.Exists(targets))
    {
        var tm = Regex.Match(File.ReadAllText(targets), @"<RynthCoreSdkApiVersion>(\d+)<");
        if (tm.Success) res.SdkTargetsVersion = int.Parse(tm.Groups[1].Value);
    }
    return res;
}

// RynthCoreHost-medlem -> de API-felter (uden "Fn") som dets krop bruger.
// Et medlem er "selvbeskyttet" når kroppen selv tjekker Has*, _api.Version eller om funktionspegeren er sat.
static (Dictionary<string, HashSet<string>>, HashSet<string>) ReadHostWrappers(string file)
{
    var res = new Dictionary<string, HashSet<string>>();
    var guarded = new HashSet<string>();
    if (!File.Exists(file)) return (res, guarded);
    var lines = File.ReadAllLines(file);
    var startRx = new Regex(@"^    public\s+(?:static\s+)?(?:unsafe\s+)?(?:readonly\s+)?(?!class\b|struct\b|enum\b|const\b|event\b)[\w<>\[\]?*,. ]+?\s+(\w+)\s*(?:\(|=>|\{|$)");
    string? cur = null; var sb = new StringBuilder();
    void Flush()
    {
        if (cur == null) return;
        var fields = Regex.Matches(sb.ToString(), @"_api\.(\w+?)Fn\b").Select(m => m.Groups[1].Value).ToHashSet();
        if (fields.Count > 0) { if (!res.TryGetValue(cur, out var s)) res[cur] = s = new(); s.UnionWith(fields); }
        if (!cur.StartsWith("Has") && Regex.IsMatch(sb.ToString(), @"\bHas\w+\b|_api\.Version\s*>=|Fn\s*[!=]=\s*IntPtr\.Zero")) guarded.Add(cur);
        cur = null; sb.Clear();
    }
    foreach (var l in lines)
    {
        var m = startRx.Match(l);
        if (m.Success) { Flush(); cur = m.Groups[1].Value; }
        else if (l.StartsWith("    public ") || l.StartsWith("    private ") || l.StartsWith("    internal ")) Flush();
        if (cur != null) sb.AppendLine(l);
    }
    Flush();
    return (res, guarded);
}

static List<EventInfo> ReadEvents(string file)
{
    var res = new List<EventInfo>();
    if (!File.Exists(file)) return res;
    var lines = File.ReadAllLines(file);
    var doc = new StringBuilder();
    foreach (var l in lines)
    {
        var t = l.Trim();
        if (t.StartsWith("///")) { doc.Append(Regex.Replace(t.TrimStart('/'), "<[^>]+>", "").Trim()).Append(' '); continue; }
        var m = Regex.Match(t, @"^public\s+virtual\s+([\w?]+)\s+(\w+)\s*\(([^)]*)\)");
        if (m.Success && m.Groups[2].Value is var n && (n.StartsWith("On") || n is "Initialize" or "Shutdown"))
            res.Add(new EventInfo(n, $"{m.Groups[1].Value} {n}({m.Groups[3].Value})", Regex.Replace(doc.ToString(), @"\s+", " ").Trim()));
        if (t.Length > 0 && !t.StartsWith("//")) doc.Clear();
    }
    return res;
}

static JsonArray ReadInterfaces(List<SrcFile> files, List<Comp> comps)
{
    var res = new JsonArray();
    var nameRx = new Regex(@"const\s+string\s+InterfaceName\s*=\s*""([^""]+)""");
    foreach (var f in files.Where(f => f.Ext == ".cs"))
    {
        var nm = nameRx.Match(f.Text);
        if (!nm.Success || f.Comp == null) continue;
        var iname = nm.Groups[1].Value;
        // strukturen der ejer konstanten: nærmeste "struct X" før konstanten
        var before = f.Text[..nm.Index];
        var sm = Regex.Matches(before, @"\bstruct\s+(\w+)").LastOrDefault();
        var structName = sm?.Groups[1].Value ?? "";
        var ver = Regex.Match(f.Text[nm.Index..], @"InterfaceVersion\s*=\s*(\d+)");
        var plugin = Regex.Match(f.Text, @"const\s+string\s+PluginName\s*=\s*""([^""]+)""") is { Success: true } pm ? pm.Groups[1].Value : iname.Split('.')[0];
        var owner = comps.FirstOrDefault(c => c.PluginName != null && c.PluginName.Equals(plugin, StringComparison.OrdinalIgnoreCase));
        var members = new JsonArray();
        var doc = new StringBuilder();
        bool inStruct = false; int depth = 0;
        foreach (var l in f.Lines)
        {
            var t = l.Trim();
            if (!inStruct) { if (Regex.IsMatch(t, @"\bstruct\s+" + Regex.Escape(structName) + @"\b")) inStruct = true; else continue; }
            depth += t.Count(ch => ch == '{') - t.Count(ch => ch == '}');
            if (t.StartsWith("///")) { doc.Append(Regex.Replace(t.TrimStart('/'), "<[^>]+>", "").Trim()).Append(' '); continue; }
            var mm = Regex.Match(t, @"^public\s+delegate\*\s*unmanaged(?:\[\w+\])?\s*<(.+)>\s*(\w+);");
            if (mm.Success) members.Add(new JsonArray(mm.Groups[2].Value, "<" + mm.Groups[1].Value + ">", Regex.Replace(doc.ToString(), @"\s+", " ").Trim()));
            if (t.Length > 0 && !t.StartsWith("//")) doc.Clear();
            if (inStruct && depth <= 0 && t.Contains('}')) break;
        }
        var usedBy = comps.Where(c => c != owner && c.Kind != "shared" && files.Any(x => x.Comp == c && x.Ext == ".cs" && (x.Text.Contains(structName) || x.Text.Contains("\"" + iname + "\""))))
            .Select(c => (JsonNode)c.Key).ToArray();
        res.Add(new JsonObject
        {
            ["name"] = iname, ["version"] = ver.Success ? int.Parse(ver.Groups[1].Value) : null, ["struct"] = structName, ["file"] = f.Rel, ["repo"] = f.Repo,
            ["plugin"] = plugin, ["owner"] = owner?.Key, ["desc"] = HeaderComment(f), ["members"] = members, ["usedBy"] = new JsonArray(usedBy),
        });
    }
    return new JsonArray(res.OrderBy(x => (string)x!["name"]!).Select(x => x!.DeepClone()).ToArray());
}

static JsonArray ReadCommands(List<SrcFile> files, List<Comp> comps)
{
    // AC's egne kommandoer (og chat-kanaler), som RynthCore kun genkender, ikke ejer.
    var builtIn = new HashSet<string> { "me", "t", "tell", "r", "rt", "p", "wave", "warmhands", "f", "fellowship", "a", "allegiance", "lifestone", "h", "x", "word", "name", "demo" };
    var handlerRx = new Regex(@"(?:StartsWith\(|case\s+|==\s*|Equals\()""(/[a-z]+)[""\s]", RegexOptions.Compiled);
    var roots = new Dictionary<string, HashSet<string>>();
    foreach (var f in files.Where(f => f.Ext == ".cs" && f.Comp != null && f.Comp.Kind != "test"))
        foreach (Match m in handlerRx.Matches(f.Text))
        {
            var r = m.Groups[1].Value;
            if (builtIn.Contains(r.TrimStart('/'))) continue;
            (roots.TryGetValue(r, out var s) ? s : roots[r] = new()).Add(f.Comp!.Key);
        }
    var res = new JsonArray();
    foreach (var (root, owners) in roots.OrderBy(r => r.Key))
    {
        bool http = owners.All(o => o.Contains("StatusAgent"));
        var subRx = new Regex("\"" + Regex.Escape(root) + @"(?: ([a-z][\w-]*))?([^""]{0,90})""");
        var subs = new Dictionary<string, (int N, HashSet<string> Files, List<string> Ex)>();
        var usedBy = new HashSet<string>();
        foreach (var f in files.Where(f => f.Ext is ".cs" or ".razor" && f.Comp != null && f.Comp.Kind != "test"))
            foreach (Match m in subRx.Matches(f.Text))
            {
                var after = m.Groups[2].Value;
                if (m.Groups[1].Success == false && after.Length > 0 && char.IsLetterOrDigit(after[0])) continue; // "/rav..." er ikke "/ra"
                if (!owners.Contains(f.Comp!.Key)) usedBy.Add(f.Comp.Key);
                var sub = m.Groups[1].Success ? m.Groups[1].Value : "";
                if (!subs.TryGetValue(sub, out var e)) subs[sub] = e = (0, new(), new());
                e.Files.Add(f.Rel);
                var ex = (root + (sub.Length > 0 ? " " + sub : "") + after).Trim();
                if (e.Ex.Count < 3 && !e.Ex.Contains(ex) && ex.Length > root.Length + sub.Length + 1) e.Ex.Add(ex);
                subs[sub] = (e.N + 1, e.Files, e.Ex);
            }
        res.Add(new JsonObject
        {
            ["root"] = root, ["http"] = http,
            ["owners"] = new JsonArray(owners.OrderBy(x => x).Select(x => (JsonNode)x).ToArray()),
            ["usedBy"] = new JsonArray(usedBy.OrderBy(x => x).Select(x => (JsonNode)x).ToArray()),
            ["subs"] = new JsonArray(subs.OrderBy(s => s.Key).Select(s => (JsonNode)new JsonArray(s.Key, s.Value.N,
                new JsonArray(s.Value.Files.OrderBy(x => x).Take(6).Select(x => (JsonNode)x).ToArray()),
                new JsonArray(s.Value.Ex.Select(x => (JsonNode)x).ToArray()))).ToArray()),
        });
    }
    return res;
}

// Klasser der hedder *Settings/*Config/*Options og har gemte egenskaber (get; set;), eller statiske felter som EngineSettings.
static JsonArray ReadSettings(List<SrcFile> files)
{
    var res = new JsonArray();
    var classRx = new Regex(@"\b(?:class|record)\s+(\w*(?:Settings|Config|Options))\b");
    var propRx = new Regex(@"^\s*public\s+(?:required\s+|static\s+)?([\w<>\[\],?.]+(?:<[^>]*>)?\??)\s+(\w+)\s*\{\s*get;\s*(?:set|init);\s*\}(?:\s*=\s*(.+?);)?");
    var fieldRx = new Regex(@"^\s*public\s+(?!const\b|static\b|readonly\b|event\b|override\b|virtual\b|abstract\b|class\b|struct\b|enum\b|record\b|delegate\b|interface\b|sealed\b|partial\b)([\w\[\],?.]+(?:<[^>]*>)?\??)\s+(\w+)\s*(?:=\s*([^;]+))?;");
    var staticRx = new Regex(@"^\s*private\s+static\s+(?:readonly\s+)?([\w<>\[\],?.]+)\s+_(\w+)(?:\s*=\s*(.+?))?;");
    foreach (var f in files.Where(f => f.Ext == ".cs" && f.Comp != null && f.Comp.Kind is not ("test" or "spike")))
    {
        for (int i = 0; i < f.Lines.Length; i++)
        {
            var cm = classRx.Match(f.Lines[i]);
            if (!cm.Success || f.Lines[i].TrimStart().StartsWith("//")) continue;
            var props = new JsonArray();
            int depth = 0; bool started = false; var doc = new StringBuilder();
            bool isStatic = f.Lines[i].Contains("static class");
            for (int j = i; j < f.Lines.Length; j++)
            {
                var code = StripStrings(f.Lines[j]);
                var t = f.Lines[j].Trim();
                if (started && depth == 1)
                {
                    if (t.StartsWith("///")) doc.Append(Regex.Replace(t.TrimStart('/'), "<[^>]+>", "").Trim()).Append(' ');
                    else if (t.StartsWith("//")) doc.Append(t.TrimStart('/').Trim()).Append(' ');
                    else
                    {
                        var line = f.Lines[j];
                        var attrs = Regex.Match(line, @"^\s*(?:\[[^\]]*\]\s*)+");
                        bool ignored = attrs.Success && attrs.Value.Contains("JsonIgnore");
                        if (attrs.Success) line = line[attrs.Length..];
                        var pm = ignored ? Match.Empty : propRx.Match(line);
                        var fm = ignored || pm.Success ? Match.Empty : fieldRx.Match(line);
                        var sm = isStatic ? staticRx.Match(line) : Match.Empty;
                        var trail = Regex.Match(line, @";\s*//\s*(.*)$");
                        if (trail.Success && doc.Length == 0) doc.Append(trail.Groups[1].Value);
                        if (pm.Success) props.Add(new JsonArray(pm.Groups[2].Value, pm.Groups[1].Value, Trunc(pm.Groups[3].Value, 60), Trunc(Regex.Replace(doc.ToString(), @"\s+", " ").Trim(), 300), j + 1));
                        else if (fm.Success) props.Add(new JsonArray(fm.Groups[2].Value, fm.Groups[1].Value, Trunc(fm.Groups[3].Value.Trim(), 60), Trunc(Regex.Replace(doc.ToString(), @"\s+", " ").Trim(), 300), j + 1));
                        else if (sm.Success)
                        {
                            var n = sm.Groups[2].Value; n = char.ToUpperInvariant(n[0]) + n[1..];
                            props.Add(new JsonArray(n, sm.Groups[1].Value, Trunc(sm.Groups[3].Value, 60), Trunc(Regex.Replace(doc.ToString(), @"\s+", " ").Trim(), 300), j + 1));
                        }
                        if (t.Length > 0) doc.Clear();
                    }
                }
                foreach (var ch in code) { if (ch == '{') { depth++; started = true; } else if (ch == '}') depth--; }
                if (started && depth <= 0) break;
            }
            if (props.Count >= 3)
                res.Add(new JsonObject { ["class"] = cm.Groups[1].Value, ["comp"] = f.Comp!.Key, ["file"] = f.Rel, ["line"] = i + 1, ["repo"] = f.Repo, ["props"] = props });
        }
    }
    return res;
}

static string StripStrings(string l)
{
    var s = Regex.Replace(l, @"@?\$?""(?:\\.|""""|[^""\\])*""", "\"\"");
    s = Regex.Replace(s, @"'(?:\\.|[^'\\])'", "' '");
    var c = s.IndexOf("//");
    return c >= 0 ? s[..c] : s;
}

static string Trunc(string s, int n) => s.Length > n ? s[..n] + "…" : s;

static JsonArray ReadChangelog(RepoDef[] defs, Dictionary<string, string> roots, List<Comp> comps)
{
    var res = new List<JsonObject>();
    var shortNames = comps.Where(c => c.Kind is "plugin" or "core" or "app" or "shared" or "tool").Select(c => (c.Key, c.Short)).Where(x => x.Short.Length >= 5).ToList();
    foreach (var d in defs)
    {
        var dir = Path.Combine(roots[d.Key], "Changelog");
        if (!Directory.Exists(dir)) continue;
        foreach (var file in Directory.GetFiles(dir, "*.md").OrderBy(x => x))
        {
            var lines = File.ReadAllLines(file);
            var title = lines.FirstOrDefault(l => l.StartsWith("# "))?[2..].Trim() ?? Path.GetFileNameWithoutExtension(file);
            var date = lines.Select(l => Regex.Match(l, @"^Date:\s*(\S+)")).FirstOrDefault(m => m.Success)?.Groups[1].Value
                ?? Regex.Match(Path.GetFileName(file), @"^\d{4}-\d{2}-\d{2}").Value;
            var plugin = lines.Select(l => Regex.Match(l, @"^(?:Plugin|Plugins|Component|Engine):\s*(.+)$")).FirstOrDefault(m => m.Success)?.Groups[1].Value.Trim();
            var body = lines.Where(l => !l.StartsWith("# ") && !Regex.IsMatch(l, @"^(Date|Plugin|Plugins|Component|Engine):")).ToArray();
            var text = string.Join("\n", lines);
            var mentions = shortNames.Where(s => Regex.IsMatch(text, @"\b" + Regex.Escape(s.Short) + @"\b")).Select(s => (JsonNode)s.Key).ToArray();
            var heads = lines.Where(l => l.StartsWith("## ")).Select(l => (JsonNode)l[3..].Trim()).ToArray();
            res.Add(new JsonObject
            {
                ["repo"] = d.Key, ["file"] = "Changelog/" + Path.GetFileName(file), ["date"] = date, ["title"] = title, ["plugin"] = plugin,
                ["summary"] = FirstParagraph(body), ["sections"] = new JsonArray(heads), ["mentions"] = new JsonArray(mentions),
            });
        }
    }
    return new JsonArray(res.OrderByDescending(x => (string?)x["date"]).ThenBy(x => (string?)x["file"]).Select(x => (JsonNode)x).ToArray());
}

// ---------------------------------------------------------------- ændringer siden sidst
static JsonObject Diff(JsonObject? prev, JsonObject cur)
{
    var o = new JsonObject
    {
        ["since"] = prev?["generated"]?.ToString(),
        ["sinceCommits"] = prev == null ? null : new JsonObject(prev["repos"]!.AsArray().Select(r => KeyValuePair.Create((string)r!["key"]!, (JsonNode?)(string)r["short"]!))),
        ["newComponents"] = new JsonArray(), ["removedComponents"] = new JsonArray(), ["newTypes"] = new JsonArray(), ["removedTypes"] = new JsonArray(),
        ["newApi"] = new JsonArray(), ["newInterfaces"] = new JsonArray(), ["newCommands"] = new JsonArray(), ["newSettings"] = new JsonArray(),
        ["newChangelog"] = new JsonArray(), ["newReleases"] = new JsonArray(), ["locDeltas"] = new JsonArray(), ["newEvents"] = new JsonArray(),
    };
    if (prev == null) return o;
    Dictionary<string, JsonNode> Comps(JsonObject d) => d["components"]!.AsArray().ToDictionary(c => (string)c!["key"]!, c => c!);
    var a = Comps(prev); var b = Comps(cur);
    foreach (var k in b.Keys.Except(a.Keys).OrderBy(x => x)) o["newComponents"]!.AsArray().Add(k);
    foreach (var k in a.Keys.Except(b.Keys).OrderBy(x => x)) o["removedComponents"]!.AsArray().Add(k);
    foreach (var k in b.Keys.Intersect(a.Keys).OrderBy(x => x))
    {
        var ta = a[k]["types"]!.AsArray().Select(t => (string)t![0]!).ToHashSet();
        var tb = b[k]["types"]!.AsArray().Select(t => (string)t![0]!).ToHashSet();
        foreach (var t in tb.Except(ta).OrderBy(x => x)) o["newTypes"]!.AsArray().Add(k + "|" + t);
        foreach (var t in ta.Except(tb).OrderBy(x => x)) o["removedTypes"]!.AsArray().Add(k + "|" + t);
        long la = Num(a[k]["loc"]), lb = Num(b[k]["loc"]);
        if (la != lb) o["locDeltas"]!.AsArray().Add(new JsonArray(k, la, lb));
    }
    foreach (var k in b.Keys.Except(a.Keys)) foreach (var t in b[k]["types"]!.AsArray()) o["newTypes"]!.AsArray().Add(k + "|" + (string)t![0]!);
    HashSet<string> Set(JsonObject d, Func<JsonObject, IEnumerable<string>> f) { try { return f(d).ToHashSet(); } catch { return new(); } }
    void Add(string key, Func<JsonObject, IEnumerable<string>> f) { var sa = Set(prev, f); foreach (var x in Set(cur, f).Where(x => !sa.Contains(x)).OrderBy(x => x)) o[key]!.AsArray().Add(x); }
    Add("newApi", d => d["api"]!["fields"]!.AsArray().Select(x => (string)x!["n"]!));
    Add("newEvents", d => d["events"]!.AsArray().Select(x => (string)x!["n"]!));
    Add("newInterfaces", d => d["interfaces"]!.AsArray().SelectMany(x => new[] { (string)x!["name"]! }.Concat(x["members"]!.AsArray().Select(m => (string)x["name"]! + "." + (string)m![0]!))));
    Add("newCommands", d => d["commands"]!.AsArray().SelectMany(x => x!["subs"]!.AsArray().Select(s => ((string)x["root"]! + " " + (string)s![0]!).Trim())));
    Add("newSettings", d => d["settings"]!.AsArray().SelectMany(x => x!["props"]!.AsArray().Select(p => (string)x["comp"]! + "|" + (string)x["class"]! + "." + (string)p![0]!)));
    Add("newChangelog", d => d["changelog"]!.AsArray().Select(x => (string)x!["repo"]! + "/" + (string)x["file"]!));
    Add("newReleases", d => d["releases"]!.AsArray().Select(x => (string)x!["repo"]! + "/" + (string)x["commit"]!));
    return o;
}

static long Num(JsonNode? n) => n == null ? 0 : long.TryParse(n.ToJsonString(), out var v) ? v : 0;

static JsonArray History(JsonObject? prev, JsonObject cur)
{
    var h = prev?["history"]?.AsArray().Select(x => x!.DeepClone()).ToList() ?? new List<JsonNode>();
    var ch = cur["changes"]!;
    h.Insert(0, new JsonObject
    {
        ["generated"] = cur["generated"]!.ToString(),
        ["commits"] = string.Join(" · ", cur["repos"]!.AsArray().Select(r => (string)r!["name"]! + " " + (string)r["short"]!)),
        ["components"] = cur["components"]!.AsArray().Count,
        ["types"] = cur["components"]!.AsArray().Sum(c => c!["types"]!.AsArray().Count),
        ["api"] = (int?)cur["api"]!["current"],
        ["newTypes"] = ch["newTypes"]!.AsArray().Count, ["newApi"] = ch["newApi"]!.AsArray().Count,
        ["newCommands"] = ch["newCommands"]!.AsArray().Count, ["newSettings"] = ch["newSettings"]!.AsArray().Count,
        ["first"] = prev == null,
    });
    return new JsonArray(h.Take(30).ToArray());
}

record RepoDef(string Key, string Name, string Url, string Marker);
record GitInfo(string Branch, string Commit, string Short, string Date, string Subject, int CommitCount, string FirstDate, string Url);
record Commit(string Hash, string Short, string Date, string Subject, List<string> Files);
record ApiField(string Name, int? Version, int Index, string? Sig, string? Note) { public List<string> UsedBy { get; set; } = new(); }
record EventInfo(string Name, string Sig, string Doc);
sealed class ApiInfo
{
    public List<ApiField> Fields { get; } = new();
    public List<(int V, string Text)> VersionNotes { get; } = new();
    public int Current { get; set; }
    public int Baseline { get; set; }
    public int SdkTargetsVersion { get; set; }
}
sealed class ApiUse { public int Calls; public int Checks; public int Guarded; public HashSet<string> Files = new(); }
sealed class TypeInfo(string name, string kind, string file, int line)
{
    public string Name { get; } = name; public string Kind { get; } = kind; public string File { get; } = file; public int Line { get; } = line;
    public int Parts { get; set; }
}

sealed class SrcFile
{
    static readonly HashSet<string> TextExt = new(StringComparer.OrdinalIgnoreCase) { ".cs", ".c", ".h", ".cpp", ".lua", ".razor", ".axaml", ".xaml", ".ps1", ".py", ".js", ".css", ".html", ".md", ".csproj", ".props", ".targets", ".json", ".sh", ".yml" };
    public SrcFile(string repo, string root, string full)
    {
        Repo = repo; Full = full;
        Rel = Path.GetRelativePath(root, full).Replace('\\', '/');
        Ext = Path.GetExtension(full).ToLowerInvariant();
        IsText = TextExt.Contains(Ext) && new FileInfo(full).Length < 4_000_000;
    }
    public string Repo { get; }
    public string Full { get; }
    public string Rel { get; }
    public string Ext { get; }
    public bool IsText { get; }
    public Comp? Comp { get; set; }
    string? _text; string[]? _lines;
    public string Text => _text ??= IsText ? System.IO.File.ReadAllText(Full) : "";
    public string[] Lines => _lines ??= Text.Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
}

sealed class Comp(string repo, string name, string dir, string? csproj, string kind)
{
    public string Repo { get; } = repo;
    public string Name { get; } = name;
    public string Dir { get; } = dir;
    public string? Csproj { get; } = csproj;
    public string Kind { get; } = kind;
    public string Key => Repo + ":" + Name;
    public string Short => Regex.Replace(Regex.Replace(Name, @"^RynthCore\.Plugin\.", ""), @"^RynthCore\.", "");
    public string? Description { get; set; }
    public string? Tfm, OutputType, Rid, PluginName;
    public bool Aot;
    public uint? MinEngineApi;
    public int FileCount, Loc;
    public Dictionary<string, int> ExtCounts { get; } = new();
    public List<string> ProjectRefs { get; } = new();
    public List<string> ExternalRefs { get; } = new();
    public List<(string Id, string Version)> Packages { get; } = new();
    public List<(string Name, bool Optional)> PluginDeps { get; } = new();
    public List<(string Path, string Comp)> Linked { get; } = new();
    public List<(string Path, int Files, int Loc)> Folders { get; } = new();
    public List<string> Docs { get; } = new();
    public Dictionary<string, TypeInfo> Types { get; } = new();
    public Dictionary<string, ApiUse> ApiUse { get; } = new();
    public HashSet<string> Events { get; } = new();
    public List<Commit> Commits { get; } = new();
}

static class Rx { public static readonly Regex TypeRx = new(@"^\s*(?:\[[^\]]*\]\s*)*(?:(?:public|internal|private|protected|file|static|sealed|abstract|partial|readonly|unsafe|ref|new)\s+)*(class|struct|interface|enum|record(?:\s+struct|\s+class)?)\s+([A-Za-z_]\w*)", RegexOptions.Compiled); }
