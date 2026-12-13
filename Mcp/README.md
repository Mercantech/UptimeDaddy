# UptimeDaddy MCP

Lokal .NET 10-server til MCP over stdio. Den bruger UptimeDaddys almindelige API med din Mercantec-identitet. Der åbnes ingen offentlig serverport, og klienten skal hverken have databasenøgler eller adgang til Dokploy.

## Windows og Codex

Kør fra repoets rod i PowerShell med .NET 10 SDK og Codex installeret.

```powershell
$app = Join-Path $env:LOCALAPPDATA 'UptimeDaddy\Mcp\app'
dotnet publish Mcp/UptimeDaddy.Mcp.csproj -c Release -o $app
$dll = Join-Path $app 'UptimeDaddy.Mcp.dll'
dotnet $dll --login
codex mcp add uptimedaddy -- dotnet $dll
codex mcp get uptimedaddy
```

Åbn en ny Codex-session for at bruge værktøjerne. Ved opgradering skal du lukke aktive MCP-processer og gentage publish. Andre MCP-klienter kan bruge samme kommando `dotnet` med den absolutte DLL-sti som eneste argument.

Login åbner Mercantec Auth i standardbrowseren med den offentlige klient `uptimedaddy-mcp`, PKCE S256 og returadressen `http://127.0.0.1:53684/auth/mercantec/callback`. Den lokale lytter lukker efter svaret eller fem minutter. Sessionen beskyttes med Windows DPAPI for den aktuelle bruger. Brug `dotnet $dll --logout` for at slette den lokale MCP-session. Brug `codex mcp remove uptimedaddy` for at fjerne registreringen.

## Importér domæner

1. Brug `list_workspaces` og vælg det konkrete arbejdsområdes `id`. Sammenhold `personal`, `role` og navnet. Brug `list_monitors` med `workspaceId` for at se værter og seneste status. Det aktive arbejdsområde i webappen ændres ikke.
2. Kald `portfolio_sites` med fx `{"roots":["mercantec.tech","mags.dk","lup.dk","gf2.dk"]}`. Værktøjet læser [Sites Overview](https://sites.mercantec.tech/api/sites). Direkte tunneller og yderligere ruter kan medtages via `extraHosts`. Kun navne under de valgte domæner accepteres. Wildcards, historiske DNS-poster og udbydernes kontrolpaneler hentes ikke automatisk.
3. Gennemgå de returnerede `targets`, eller lav en egen liste. Brug et stabilt GET-endpoint uden login, hemmeligheder eller bivirkninger. Kald `plan_import` med fx følgende argumenter, hvor 123 er et fiktivt arbejdsområde.

```json
{
  "workspaceId": 123,
  "intervalSeconds": 300,
  "targets": [
    { "host": "www.example.org" },
    { "host": "api.example.org", "path": "/health", "statusCodes": "200-299" }
  ]
}
```

4. Kontrollér `workspace`, `missing`, `existing` og `duplicates`. Send præcis de samme argumenter til `import_domains` med `planId` fra planen. En ændret plan kræver en ny forhåndsvisning. Nye tjek aktiveres straks og følger arbejdsområdets eksisterende alarmregler.
5. Se `created`, `existing` og eventuelle `missing` efter genlæsning. Kør en ny plan efter afbrydelse eller delvis import. Allerede oprettede monitorer bevares. Hvert API-kald gemmes separat.

Importen understøtter 1–500 mål pr. kald, ét HTTPS GET-tjek pr. ny vært og intervaller fra 60 sekunder til 31 dage. Standard er fem minutter, stien `/`, omdirigeringer slået til og HTTP 200–299. Samme værtsnavn med andre stier, protokoller eller porte betragtes som eksisterende. Ingen funktion redigerer eller sletter tjek. For værter bag login kan et vellykket svar være selve loginsiden.

## Docker og test

En klient i Docker kan få et kortlivet Mercantec-access-token fra sit eget sikre miljø via `UPTIMEDADDY_ACCESS_TOKEN`. Tokenet gemmes ikke af serveren og skal fornyes af klienten. En anden API-origin kan vælges via `UPTIMEDADDY_URL`. Den skal bruge HTTPS, bortset fra lokale loopback-tests. Den lokale Windows-session bruges kun til standardadressen `https://uptimedaddy.mercantec.tech`.

```sh
docker build -t uptimedaddy-mcp ./Mcp
docker run --rm -i -e UPTIMEDADDY_ACCESS_TOKEN uptimedaddy-mcp
```

Integrationstesten starter en lokal API-kopi med testdata og kalder den rigtige MCP-server over stdio. Den kræver Node 22 og ingen ekstern konto.

```sh
dotnet build Mcp/UptimeDaddy.Mcp.csproj -c Release
node Mcp/tests/smoke.mjs
```
