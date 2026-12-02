# RynthAI metadatakatalog

(English: see README.md)

En søgbar hjemmeside over RynthCore, RynthSuite og RynthRemote, genereret fra repoerne.
Søsterkatalog til DreamWeave-kataloget, med samme opbygning.

**Online:** https://draxxd.github.io/RynthAI-Metadata-Catalog/ (repo: https://github.com/DraxxD/RynthAI-Metadata-Catalog).
Webudgaven opdaterer sig selv: en GitHub Action genererer kataloget hver nat og committer kun, når et af de tre repos har nye commits. Kør den i hånden under **Actions > Update catalog > Run workflow**.

Der er ingen database her, så kataloget beskriver koden: projekter, typer, plugin-API'et
(og hvilken version hver funktion kom i), plugin-events, interfaces mellem plugins,
chatkommandoer, indstillinger, changelog og releases.

## Filer

| Fil | Hvad |
|---|---|
| `index.html` / `index.en.html` | Selve kataloget på dansk / engelsk. Åbn i din browser. Der er et sprogskift øverst. |
| `opdater-katalog.cmd` | Dobbeltklik for at generere kataloget igen og åbne det. |
| `RynthKatalog.cs` | Generatoren (C#, kører med `dotnet run`, ingen NuGet-pakker). |
| `katalog-template.html` | Sidens layout og tekster på begge sprog. Generatoren fylder data ind og skriver begge sprogudgaver. |
| `README.md` | Engelsk vejledning (hvis kataloget deles med Drakkon). |
| `katalog-data.json` | Data fra seneste kørsel. Bruges til at vise "Ændringer siden sidst". |
| `katalog-data.forrige.json` | Data fra kørslen før (findes efter anden kørsel). |
| `repos\` | Generatorens egne kloner af de tre repos (laves ved første kørsel, ikke i git). |
| `.github/workflows/update-catalog.yml` | Den automatiske opdatering på GitHub. |

## Opdatering, når Drakkon har udgivet en ny release

1. Dobbeltklik på `opdater-katalog.cmd`.
2. Se fanen **Ændringer** i kataloget. Den viser nye komponenter, typer, API-funktioner,
   kommandoer, indstillinger og changelog-noter siden sidst.

Det er det hele: generatoren laver selv `git pull` i sine egne kloner i `repos\`.

## Hvor finder den repoerne?

I denne rækkefølge: `--core/--suite/--remote <sti>`, `.\repos\<navn>`, mapper ved siden af
(`..\RynthCore`, `..\..\RynthCore`, `..\..\..\RynthCore`), `%USERPROFILE%\source\repos\<navn>`,
`%USERPROFILE%\source\<navn>` og `Documents\GitHub\<navn>`. Findes de ikke, klones de fra GitHub
ind i `.\repos\`.

Har du din egen klon (fx din fork til pull requests), læser generatoren den, men den kører aldrig
`git pull` eller ændrer noget i den. Peg på den med
`dotnet run RynthKatalog.cs -- --suite <sti til din klon>`.

`--no-fetch` springer kloning og pull over.

## Bemærk

- RynthSuites projekter refererer RynthCore med `..\..\..\RynthCore\...`. Generatoren finder referencen
  selv om repoerne ligger et andet sted, men for at *bygge* RynthSuite skal de to repos ligge side om side.
- "Has-tjek" på plugin-siderne er fundet med tekstsøgning, ikke ved at bygge koden. Det er en god
  rettesnor, ikke et bevis.
