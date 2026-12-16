# UptimeDaddy

UptimeDaddy begyndte som et H5-projekt på Mercantec. [Daniel](https://github.com/Danielsteenberg-bot) skabte UptimeDaddy-figuren og stod for det visuelle design, frontenden og kontotjenesten i Go. [Kevin](https://github.com/KevinNielsen00) byggede API’et i C#, og [Kim](https://github.com/krixzy) stod for målingerne i Ruby og serveropsætningen. [Mathias](https://github.com/MAGS-GH) har siden videreudviklet og vedligeholdt platformen.

Se shoutouts og teknisk oversigt i web-appen under **Holdet** (`/developers`).

## UptimeDaddy 2.0

Platformen samler web-, API- og infrastrukturovervågning, hændelser, vagtplaner og offentlige statussider i personlige og fælles arbejdsområder. Login sker via Mercantec Auth.

Se [faseplan, lokal start, kontomigrering og drift](docs/uptimedaddy-2.md).

[LUP-integrationen](docs/lup.md) genbruger godkendte HTTPS-tjek og styrer pauser for de tjek, LUP selv opretter.

Med [UptimeDaddy MCP](Mcp/README.md) kan du se monitorer og importere en portefølje fra Sites Overview, Dokploy eller en domæneliste. Du kan gennemgå, hvad der mangler, før du aktiverer nye tjek.
