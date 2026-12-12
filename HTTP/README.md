# Måletjenesten i Ruby

Kør hele stakken via Compose i projektets rod. Til en separat måletjeneste i Docker bruges `HTTP/docker-compose.yaml`. API og Mosquitto skal være tilgængelige på et betroet privat net. Den separate Compose-fil bruger de lokale porte 8080 og 11883 som standard.

## Konfiguration

| Variabel | Funktion |
| --- | --- |
| `API_HOST`, `PORT_WEBSITES` | Internt værtsnavn og port til .NET. Standard i rodfilen er `uptimedaddy-api` og `8080`. |
| `WORKER_KEY` | Samme tilfældige tjenestenøgle på API og Ruby, mindst 32 tegn. |
| `WORKER_KEY_FILE` | Alternativ sti til en nøglefil, hvis miljøvariablen er tom. |
| `MQTT_HOST`, `MQTT_PORT` | Internt værtsnavn og port til broker. Standard i rodfilen er `mqtt` og `1883`. |
| `MAX_THREADS` | Samtidige aktive tjek, standard 5. Forhåndstest har to egne tråde. |
| `HTTP_CHECK_MAX_ATTEMPTS` | Antal forsøg, standard 3. POST og forhåndstest udføres kun én gang. |
| `HTTP_CHECK_RETRY_DELAY_SEC_MIN`, `HTTP_CHECK_RETRY_DELAY_SEC_MAX` | Pausen mellem forsøg er som standard 5–10 sekunder. |
| `HTTP_ALLOWED_HOSTS` | Kun til isoleret test. Kommaseparerede, eksakte værtsnavne på interne testservere. Tom i normal drift. |

## Måleformat version 2

Ruby henter opgaver fra `GET /api/Monitors` med headeren `X-Worker-Key`. API'et returnerer kun aktive opgaver uden heartbeat. Et job har eget `id`, `monitorId`, `configVersion`, `intervalTime` i sekunder, `checkType`, `fullUrl` og `options`. Uændrede tjek beholder deres næste måletid. Efter en afbrydelse eller besked på `uptime/monitors/+` opdateres hele listen. Derudover genindlæses den hvert minut.

- Web og API understøtter GET, HEAD, OPTIONS og POST uden forespørgselsindhold. HEAD kan kun bruges uden indholdsvalidering. Ved tekst- og JSON-krav er grænsen for svarindhold 1 MiB.
- DNS kan kontrollere en forventet IPv4- eller IPv6-adresse. TCP tjekker forbindelse til den valgte port. TLS kontrollerer tillidskæde, værtsnavn og certifikatets gyldighed. Nært forestående udløb vises separat fra nedetid.
- Hvert tjek har egne regler, også når adresserne er ens. Ruby publicerer til `uptime/measurements` med et unikt `sample_id`, UTC-måletid, konfigurationsversion og måleresultat. HTTP-status og samlet udfald gemmes særskilt.
- Forhåndstest bruger `uptime/ping/requests` og `uptime/ping/responses` og gemmes ikke som målinger.
- .NET håndterer heartbeat direkte via `POST /api/heartbeat` og headeren `X-Heartbeat-Key`. Nøglen udleveres ved oprettelse eller rotation og skal opbevares sikkert af jobbet.

Med `MEASUREMENT_SPOOL` gemmer Ruby uafsendte målinger på disk. Standardopsætningen i roden bruger et vedvarende volumen på `/var/spool/uptimedaddy`. En genstart genbruger målingens `sample_id`, og filen slettes efter brokerens PUBACK. Kvitteringen dækker brokeren og garanterer ikke lagring i databasen. Uden en skrivbar mappe bruges hukommelsen. Kontrollér tidsstempler og dækning efter en genstart.

## Test

```sh
docker build -t udd-checks-spec ./HTTP/http_requester
docker run --rm --network none udd-checks-spec bundle exec rspec --format documentation
```

Testene benytter lokale svar, inklusive en midlertidig HTTP-server, og kræver ingen eksterne mål.

## Lokal prøve med HTTP 200 og 503

I et særskilt testmiljø sættes `HTTP_ALLOWED_HOSTS=fixture` og `docker-compose.qa.yml` inkluderes sammen med Compose-filerne i roden. Tilføj en monitor på `http://fixture:7000/health`. API-tjekket kan forvente feltet `status` med værdien `healthy`. Stien `/slow` forsinker svaret 400 ms, og `/redirect` svarer 302 til `/health`.

Skift udfald i den samme Compose-stack med `docker compose exec -T fixture ruby /app/server.rb 503` og derefter `docker compose exec -T fixture ruby /app/server.rb 200`. Brug samme `-f`- og projektvalg som ved opstart. Kun et lokalt proceskald kan skifte tilstanden. Testserveren har ingen offentlig rute.
