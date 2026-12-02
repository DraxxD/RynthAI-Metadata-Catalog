# RynthAI metadata catalog

A searchable web page over RynthCore, RynthSuite and RynthRemote, generated from the repositories.
Built by Corma.

**Open the catalog:** https://draxxd.github.io/RynthAI-Metadata-Catalog/ (English: [index.en.html](https://draxxd.github.io/RynthAI-Metadata-Catalog/index.en.html))

It updates itself: a GitHub Action regenerates it every night from the latest RynthCore, RynthSuite and RynthRemote, and commits only when one of them has new commits. Run it by hand under **Actions > Update catalog > Run workflow**.

There is no database here, so the catalog describes the code: every project (csproj) with its
references, plugin dependencies, linked shared source, types, folders, docs and commit history;
the plugin API table (`RynthCoreApiNative`) with the version each function arrived in and which
components call it (and whether behind a `Has*` check); the plugin events (`RynthPluginBase`);
the interfaces plugins offer each other (`Plugins/Shared/*Api.cs`); chat commands and the
StatusAgent's HTTP endpoints; settings classes with defaults and comments; and the changelog
notes and releases. Each run is compared with the previous one, so the **Changes** page lists
what is new since the last run.

## Files

| File | What |
|---|---|
| `index.en.html` / `index.html` | The catalog in English / Danish. Open in a browser. Same data, one language switch in the header. |
| `RynthKatalog.cs` | The generator: a .NET 10 file-based app, no NuGet packages. |
| `katalog-template.html` | Page layout and text in both languages. The generator injects the data and writes both versions. |
| `katalog-data.json` (+ `.forrige.json`) | Data from the latest (and previous) run, used for the Changes page. |
| `opdater-katalog.cmd` | Windows shortcut: runs the generator and opens the catalog. |
| `repos\` | The generator's own clones of the three repositories (made on the first run). |

## Running it

Requires the .NET 10 SDK and git.

```
dotnet run RynthKatalog.cs
dotnet run RynthKatalog.cs -- --core <RynthCore> --suite <RynthSuite> --remote <RynthRemote> --out <folder> --no-fetch
```

Repositories are looked up via the arguments, then `.\repos\<name>`, sibling folders
(`..\<name>` up to three levels), `%USERPROFILE%\source\repos\<name>`, `%USERPROFILE%\source\<name>`
and `Documents\GitHub\<name>`. If not found, they are cloned from GitHub into `.\repos\`.
Clones the generator made itself are updated with `git pull --ff-only` on each run; any other clone
is only read, never changed. `--no-fetch` skips cloning and pulling.

The generator only reads the source. It never builds, runs or changes the code.

## How it finds things

- Projects: every `*.csproj`; source folders without one (linked shared code, native C, scripts) become pseudo-components.
- API versions: the `// vNN` markers in `RynthCoreApiNative.cs` and the notes in `PluginContractVersion.cs`.
- API use: `Host.X` / `_host.X` calls resolved through `RynthCoreHost`; a wrapper that checks `Has*`/`_api.Version` itself counts as guarded.
- Commands: roots that a component checks for (`StartsWith("/ra")`, `case "/ra"` …), subcommands from string literals.
- Settings: classes named `*Settings`/`*Config`/`*Options` with at least three saved fields; `[JsonIgnore]` fields are left out.

All of this is text matching, not compilation, so treat it as a strong guide rather than proof.
