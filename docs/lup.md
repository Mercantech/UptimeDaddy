# UptimeDaddy til LUP

LUPs server sender én samlet liste med de webadresser, som projekterne bruger. UptimeDaddy finder målingerne og håndterer oprettelse og pause. Adgangen er adskilt fra login med Mercantec Auth.

## Opsætning i Dokploy

Brug miljøvariabler på API-tjenesten. Uden en integrationsnøgle er ruten slået fra.

| Variabel | Funktion |
| --- | --- |
| `LUP_INTEGRATION_KEY` | Tilfældig nøgle til denne integration på mindst 32 tegn. Brug en separat nøgle pr. miljø, kun på de to servere. |
| `LUP_REUSE_WORKSPACE_ID` | Id for det personlige arbejdsområde. Området skal være aktivt og have én ejer tilknyttet Mercantec Auth. |
| `LUP_ALLOWED_DOMAINS` | Kommaseparerede domæner, inklusive deres underdomæner, der må genbruges fra det personlige område. Tom liste giver intet personligt genbrug. |
| `LUP_WORKSPACE_ID` | Valgfrit id for ejerens fælles arbejdsområde med navnet **LUP**. Hvis feltet er tomt, finder serveren det entydige område med det navn eller opretter det ved første synkronisering med skrivning. Ejerens aktive arbejdsområde ændres ikke. |
| `LUP_INTERVAL_SECONDS` | Interval for nye monitorer, normalt 60 sekunder. Gyldigt interval er 30 til 86.400 sekunder. En ny sti på en eksisterende monitor følger dens interval. |

Efter første oprettelse kan du fastholde det returnerede arbejdsområde i `LUP_WORKSPACE_ID`. Hvis et angivet id, navnet eller ejerskabet ikke passer, afviser API’et synkroniseringen. Ved flere mulige arbejdsområder skal id’et angives.

## Afprøv før aktivering

Send `POST /api/integrations/lup/sync` over HTTPS med `Content-Type: application/json` og tjenestens nøgle i `X-LUP-Key`. Send begge booleske felter eksplicit. Send højst 512 adresser pr. kald.

```json
{
  "urls": ["https://projekt.example.org/", "https://projekt.example.org/status"],
  "complete": true,
  "preview": true
}
```

- Med `preview: true` foretager API’et opslag og returnerer den forventede handling uden at oprette arbejdsområde, ændre målinger eller sende jobs. Kontrollér `items`, `pauses` og `workspaceId` før aktivering. Et tomt arbejdsområde kan oprettes med en tom liste, `preview: false` og `complete: false`.
- Med `preview: false` kan UptimeDaddy oprette og genoptage tjek. Brug kun `complete: true`, når listen omfatter alle projekters adresser. En komplet, tom liste sætter alle LUPs egne aktive tjek på pause. Opdel aldrig en komplet liste i flere komplette kald.
- Brug `complete: false` ved manglende data fra Dokploy. Fejl og flertydige match i listen forhindrer også pauser. Et gentaget kald genlæser data og genbruger oprettede tjek. Afbryd synkroniseringen i LUP ved driftsproblemer. Fjern nøglen for at afvise nye kald. Allerede aktive målinger fortsætter.
- Kontroller arbejdsområdets alarmindstillinger inden nye målinger aktiveres. Et nyt tjek kan udløse en alarm. Ved pause stopper UptimeDaddy målingen og afslutter det berørte tidsrum uden at sende en besked om genoprettet drift.

## Svar og afgrænsning

`items` indeholder den efterspurgte adresse, `state`, `checkedAt` i UTC, `responseMs`, `action`, `owned` og `downtimeSeconds` for de seneste 24 timer. Der udleveres ingen monitorliste, kontrolkrav, log, svarindhold eller loginoplysninger. `paused` tæller de tjek, der er eller ville blive sat på pause af kaldet. `pauses` viser deres adresser.

| Felt | Værdier |
| --- | --- |
| `state` | `online`, `offline`, `pending` før første måling, `unknown` ved for gammel måling, `ambiguous` ved flere mulige match eller `error` ved afvist mål. |
| `action` | `reuse` for et eksisterende tjek, `create` for et nyt, `resume` ved genoptagelse eller `keep` uden ændring. |

Tjenesten accepterer offentlige HTTPS-adresser på port 443 uden loginoplysninger, parametre eller fragment. Den matcher webtjek på protokol, vært og sti og kontrollerer DNS ved registrering. Måletjenesten kontrollerer igen ved hvert kald og binder forbindelsen til en godkendt IP. Nye LUP-tjek følger ingen viderestillinger.

Oprettelse sker kun i **LUP**. Tjenesten må kun sætte egne tjek på pause på deres oprindelige adresse i samme arbejdsområde. Pauser bevarer målinger og tjek-id. Den første nye måling afgør status efter genoptagelse. Genbrugte tjek i det personlige arbejdsområde fortsætter uafhængigt af LUP.

## Test

CI kører begge .NET-testprojekter. `UPTIME_LUP_TEST_DB` skal pege på en isoleret PostgreSQL-database med navnet `lupqa`. Integrationstesten bruger fiktive adresser og en lokal erstatning for DNS. Den efterprøver samtidige kald, oprettelse, genbrug, pause og genoptagelse efter genstart. Måletjenestens tests ligger i `HTTP/http_requester/spec` og køres med `bundle exec rspec`.
