# RynthAI metadatakatalog (RynthCore / RynthSuite / RynthRemote)

## Hvad
Søgbar hjemmeside over de tre Rynth-repos, så Nico kan lære arkitekturen og give Claude præcis kontekst. Genereres, den skrives ikke i hånden, så den kan opdateres i takt med Drakkons releases. Søsterkatalog til DreamWeave-kataloget (`..\DwKatalog.cs`), samme udseende og opbygning (Oversigt, Begreber, Byg med Claude, Ændringer, ordbøger, en side pr. "tabel").

Placering på Nicos PC: `G:\DW-Stage-Corma\Metadatakatalog\RynthAI\`
- `RynthKatalog.cs`: generator (.NET 10 file-based app, `#:property PublishAot=false`, ingen NuGet-pakker)
- `katalog-template.html`: layout + tekster på dansk og engelsk i én fil. Generatoren erstatter `/*__KATALOG_DATA__*/null` med JSON og `/*__LANG__*/"da"` med sproget, og skriver `index.html` + `index.en.html`.
- `opdater-katalog.cmd`: dobbeltklik, så køres generatoren og index.html åbnes
- `index.html`, `index.en.html`, `katalog-data.json`, `katalog-data.forrige.json`: output
- `repos\`: generatorens egne kloner (laves ved første kørsel, `git pull --ff-only` ved hver kørsel)
- `LAES-MIG.md`, `README.md`

Forskel fra DW-kataloget: ingen database. "Skemaet" er koden. Én skabelon med begge sprog i stedet for to.

## Opdateringsflow (når Drakkon udgiver en release)
1. `opdater-katalog.cmd`
2. Tjek fanen Ændringer

## Datamodel (det der svarer til DW's tabeller/kolonner/properties)
| DW-katalog | RynthAI-katalog |
|---|---|
| database (auth/shard/world) | repo (RynthCore/RynthSuite/RynthRemote) |
| tabel | komponent = csproj (eller kildemappe uden csproj) |
| kolonner, nøgler | typer, mapper, NuGet-pakker |
| FK / logiske relationer | ProjectReference, plugin-afhængigheder, linkede kildefiler, plugin-interfaces |
| property-ordbog (enums) | plugin-API'et (RynthCoreApiNative + version pr. funktion), events, interfaces, kommandoer, indstillinger |
| update-scripts | changelog-noter (`Changelog/*.md`) + releases ("Snapshot for release …") |
| rækketal | kodelinjer |

## Datakilder i generatoren
- `*.csproj` (XML): TargetFramework, PublishAot, RuntimeIdentifier, RynthPluginMinEngineApi/Description, ProjectReference (også på tværs af repos via repo-navn i stien), PackageReference, RynthPluginDependency, `Compile Include … Link`
- Typer: regex over `.cs` (class/struct/interface/enum/record; partial lægges sammen)
- API: `src/RynthCore.PluginSdk/RynthCoreApiNative.cs` (felter `XxxFn` i rækkefølge; `// vNN` sætter version; felter før første markering = ≤61), `src/RynthCore.Engine/Plugins/PluginContractVersion.cs` (Current + versionsnoter), `BaselineApiVersion` i RynthCoreHost.cs, `RynthCoreSdkApiVersion` i SDK-targets
- API-brug: `Host.X` / `_host.X` / `host.X` → RynthCoreHost-medlem → de `_api.XxxFn` medlemmet bruger. Medlem der selv tjekker `Has*`/`_api.Version`/`!= IntPtr.Zero` = beskyttet (◐)
- Events: `public virtual … On*(…)` i RynthPluginBase.cs + `override` i komponenterne
- Interfaces: `const string InterfaceName` i `Plugins/Shared/*Api.cs`, medlemmer = `delegate* unmanaged` felter; ejer via `PluginName`; brugere = komponenter der nævner struct-navnet eller navnestrengen
- Kommandoer: rødder fra `StartsWith("/x")`, `case "/x"`, `== "/x"`; underkommandoer fra strenge `"/x sub…"`; AC's egne udeladt; StatusAgent-rødder = HTTP-endpoints
- Indstillinger: klasser `*Settings|*Config|*Options` med ≥3 felter (`{ get; set; }` eller public felter, `[JsonIgnore]` udeladt; statiske `_felter` i statiske klasser som EngineSettings)
- Changelog: `Changelog/*.md` (titel, `Date:`, `Plugin:`, første afsnit, hvilke komponenter der nævnes)
- Git: `git log --name-only` → commits pr. komponent, releases fra "Snapshot for release X" og RynthRemote's "Update source feed to X"

## Første kørsel (2026-12-02)
RynthCore 09b48d0 (release 2026.11.26.1), RynthSuite 4602d92 (2026.11.26.1), RynthRemote 9716d73 (1.0.42).
177 komponenter (53 uden tests/eksperimenter, 11 plugins), 3.989 typer, ca. 516.000 kodelinjer uden tests; plugin-API v99 (175 funktioner, basis v66); 13 plugin-interfaces; 29 kommandorødder (heraf 15 HTTP-endpoints i StatusAgent); 34 indstillingsklasser; 47 changelog-noter.

## Kendte forhold
- Alt er tekstsøgning, ikke kompilering: kommandoeksempler kan indeholde hjælpetekst, og "Bruges af" for interfaces tæller også en kommentar der nævner navnet.
- Alle plugins erklærer minEngineApi 66; ingen kald over 66 uden Has-tjek eller selvbeskyttet wrapper blev fundet.
- RynthServer.*-interfaces ejes af server-plugins i det private RynthServers-repo, som ikke er med.
- At bygge RynthSuite kræver at RynthCore ligger ved siden af (`..\..\..\RynthCore`); kataloget kræver det ikke.
