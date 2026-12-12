# UptimeDaddy 2.0

[Produktplan](https://chatgpt.com/space/page_ef0463743f448191954fd48a7a12af10) · [Detaljeret faseplan](https://chatgpt.com/space/page_033bc2af8f0c81918754b986af4bc96e)

## Drift og ansvar

En monitor samler en vært og en eller flere stier. Hvert tjek har type, interval, konfiguration og eget resultat. Browseren taler med nginx gennem samme origin på `/api`. Kun webcontaineren er på Traefik-nettet. .NET har ansvaret for adgang, opgaver, målinger, hændelser og leveringskø. Ruby udfører netværkstjek og henter sit opgaveøjebliksbillede via det interne net. Heartbeats går direkte til API'et. PostgreSQL er autoritativ. MQTT bruges til beskeder og opdateringer. Go vedligeholder den gamle kontotabel og håndterer Discord og planlagte rapporter.

| Fase | Leverance | Sådan kontrolleres den |
| --- | --- | --- |
| 1 | Isoleret drift og målinger | Skift testtjenesten mellem 200 og 503. Genstart MQTT og Ruby, og følg samme sti. |
| 2 | Login og kontokobling | Prøv et udløbet og et aktivt gammelt login. Genbrug en bekræftelse og kontrollér manuel behandling. |
| 3 | Arbejdsområder, roller, dashboard | Prøv invitation, skift, adgangstab og genindlæsning på mobil og computer. |
| 4 | Web, API, DNS, TCP, TLS og heartbeat | Afprøv en gyldig og en ugyldig kontrol. Manglende data skal fremgå som ukendt. |
| 5 | Hændelser og indbakke | Saml afhængigheder, tag ansvar, del sagen, offentliggør en opdatering og luk. |
| 6 | Vagter og alarmer | Prøv et vagtskifte under et nedbrud. Den nuværende vagt beholder ansvaret indtil accept. |
| 7 | Statussider og abonnementer | Åbn et gammelt link, iframe og delingsbillede anonymt. Tilmeld, bekræft og afmeld en tjeneste. |
| 8 | Vedligeholdelse | Lad et vindue udløbe under fejl. Sammenlign faktisk og justeret oppetid og kontrollér varslerne. |
| 9 | Overførsel | Kontrollér kopiens tomme historik. Flyt en hel statusside og en igangværende sag med accept. |
| 10 | Opgradering | Gendan en kopi i en isoleret database, sammenlign relationer og kontrollér proxy og sundhed før udrulning. |

## Lokal start

Brug Docker Compose med understøttelse af `!override`. Kopiér `.env.example` til `.env` og vælg en unik databaseadgangskode. Registrér testklienten i Mercantec Auth med lokal origin og den præcise callback `http://localhost:5173/auth/mercantec/callback`. Sæt `VITE_MERCANTEC_CLIENT_ID` til klientens offentlige id. Kør fra projektroden.

```sh
docker compose -f docker-compose.yml -f docker-compose.local.yml up -d --build
```

Web findes på port 5173. API'et har lokale kontroller på `http://localhost:8080/alive` og `/health`. Værtsportene er bundet til loopback. Discord-workerens sundhedssvar er `disabled` uden bot-token. E-mail kræver aktiv SMTP. Konfigurér en afgrænset testmodtager i hvert testmiljø.

Til en isoleret måleprøve sættes `HTTP_ALLOWED_HOSTS=fixture` kun i den lokale miljøfil. Tilføj `-f docker-compose.qa.yml` til startkommandoen. Opret et HTTP-tjek mod `http://fixture:7000/health`. Testtjenesten har ingen værtsport. Kør følgende kommandoer én ad gangen, og afvent målingerne mellem skift.

```sh
docker compose -f docker-compose.yml -f docker-compose.local.yml -f docker-compose.qa.yml exec -T fixture ruby /app/server.rb 503
docker compose -f docker-compose.yml -f docker-compose.local.yml -f docker-compose.qa.yml restart mqtt
docker compose -f docker-compose.yml -f docker-compose.local.yml -f docker-compose.qa.yml restart http-requester
docker compose -f docker-compose.yml -f docker-compose.local.yml -f docker-compose.qa.yml exec -T fixture ruby /app/server.rb 200
```

## Identitet og rettigheder

Mercantec Auth udsteder tokens via authorization code og PKCE. API'et bruger OIDC-opdagelse og JWKS. Den permanente identitet er `sub`. Tidligere konto-id'er bevares som ejernøgler i databasen. Der er intet offentligt lokalt login. En gyldig gammel adgangstoken kan udveksles til en kortlivet engangsbillet før første Mercantec-login. Den udløber efter højst 10 minutter og senest sammen med den gamle session. Behold den gamle `JWT_SECRET` under overgangen. Et e-mailmatch alene giver ingen adgang.

Den manuelle vej går gennem indstillingerne. Godkenderen skal kontrollere ansøgerens tilhørsforhold ad anden vej før godkendelse. En bruger kan ikke godkende egen anmodning. Godkendere vælges med kommaseparerede Mercantec-id'er i `MIGRATION_REVIEWERS` eller i filen `/var/uptimedaddy/config/MIGRATION_REVIEWERS` på API'ets vedvarende volumen. Filen har forrang og genindlæses ved ændringer. Fjern filen, hvis miljøvariablen igen skal bestemme. Uden angivne id'er kan ingen godkende.

Ejere styrer ejerskab og lukning. Administratorer styrer monitorer, statussider, alarmvalg og medlemmer under deres niveau. Operatører arbejder med målinger og hændelser og kan få særskilt ret til at offentliggøre hændelsesopdateringer. Læsere har læseadgang. En kopi får nye nøgler og tom historik. Opret en ny rapporteringsnøgle efter kopiering af et heartbeat. Ved en aktiv sag fortsætter alarmer i afsenderområdet til accept. Gennemgå relationer og modtagerens alarmindstillinger ved flytning.

## Offentlig drift

Brug `/b/<navn>` eller det faste delingslink. Et eget domæne kræver den udleverede TXT-værdi på `_uptimedaddy.<domæne>` og en rute med TLS til frontend i Dokploy. Verifikation slår kun TXT op via Cloudflares DNS-tjeneste. Et kundedomæne viser den offentliggjorte statusside på roden. Offentlige tekster og vedligeholdelsesbeskrivelser skal være egnet til kunder. Hold interne detaljer på den interne tidslinje.

Abonnementslinks skal bekræftes inden 24 timer. Der sendes kun til bekræftede abonnenter på offentliggjorte komponenter. Beskyt og sikkerhedskopiér `runtime` sammen med databasen. Den rummer databeskyttelsesnøgler, eventuelle automatisk oprettede VAPID-nøgler og lokal konfiguration. Ved eksplicit VAPID-opsætning skal offentlige og private nøgler være fra samme nøglepar.

## Opgradering og tilbageførsel

1. Kontrollér repo, gren, Compose-sti, værtsnavne og eksisterende volumener i Dokploy. Bevar `pgdata`, den oprindelige databaseadgangskode og hele miljøet. Skift aldrig produktionsdatabasen til et tomt volumen. Tag også en kopi uden for værten.
2. Ved opstart venter `prepare` på PostgreSQL og opretter workerens fælles nøgle. Ved det gamle monitorskema bliver der taget en komprimeret `pg_dump` til `upgrades:/upgrade/before-v2.dump`. Filen færdiggøres først efter kontrol med `pg_restore --list`. Herefter starter kontoskemaet og EF-migreringerne. En eksisterende kopi overskrives ikke. Dette er et engangsøjebliksbillede og erstatter ikke løbende sikkerhedskopiering.
3. Afprøv gendannelse på en separat database. Eksemplet køres kun i et isoleret Compose-projekt med et tilknyttet testarkiv og et ledigt databasenavn. Tilføj de samme Compose-filer som ved lokal start.

```sh
docker compose exec -T postgres createdb -U uptimedaddy udrestore
docker compose run --rm --no-deps --entrypoint pg_restore prepare -e -d udrestore /upgrade/before-v2.dump
docker compose exec -T postgres psql -U uptimedaddy -d udrestore -c 'SELECT count(*) FROM measurements'
```

4. Sammenlign konto, monitor, sti, historiske målinger, hændelser, alarmvalg, komponenter og delingsnøgler. Kontrollér `/api/me` uden session (401), workerens GET `/api/monitors` gennem web (404), et kendt gammelt link, social visning og en ny måling.
5. Hvis ejerskab eller publicering er forkert, stands berørte ændringer og leveringer. Gem den aktuelle database uændret. Gendan den afprøvede kopi på en separat database, afstem nyere målinger og poster og test den tidligere applikationsversion der. Skift først forbindelsen efter sammenligning. Undlad automatisk EF-nedgradering og slet aldrig volumener som led i tilbageførsel.

## Test

`.github/workflows/platform.yml` bygger web, API, Go og Ruby. Den starter et isoleret kontoskema, tester begge .NET-projekter, kører frontendens lint, build og browserprøver samt Go-testene. Ruby har sin egen RSpec-workflow. Brug `UPTIME_TEST_DB` med en separat database, hvis navn begynder med `udtest`, til API-integrationstesten. Den bruger lokalt signerede testidentiteter og en lokal mailopsamler. `UPTIME_OPERATIONS_TEST_DB` aktiverer PostgreSQL i stedet for in-memory i driftstestene. Ingen af testforbindelserne må pege på produktion.
