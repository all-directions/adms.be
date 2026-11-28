# adms.be: herbruikbaar contactformulier voor de statische sites

Eén Azure Function (`POST /api/contact`) voor de formulieren van alle Static Web Apps
(hippocampus.be, adenso.be, …). Elke website krijgt een **vast ontvangstadres** in de instellingen
van de Function. Het formulier kan dat adres niet kiezen of wijzigen, dus de Function kan niet
misbruikt worden als mailrelay, zoals het oude `CommonScripts/FormDo.aspx`.

Controles per inzending:

1. De site (`site` in de JSON) staat in de instellingen (`Sites__<sleutel>__To`).
2. De `Origin`-header hoort bij die site. Standaard is dat `https://<domein>` en `https://www.<domein>`.
3. Honeypot: is het verborgen veld `website` ingevuld, dan antwoordt de Function "ok" maar verstuurt niets.
4. Cloudflare Turnstile: de token is geldig en opgelost op dezelfde hostname als de origin.
5. Velden: maximaal 20 velden, 5000 tekens per veld en 20.000 tekens in totaal. Het e-mailadres
   moet geldig zijn, zonder regeleinden (geen header-injectie).
6. De mail gaat via de API van Brevo naar het vaste adres. Het adres van de bezoeker wordt de Reply-To.

Het formulier mag een eigen onderwerp meesturen (`"subject"`), bv. voor een reservatieaanvraag. Dat wordt
opgeschoond (geen regeleinden, max. 120 tekens) en krijgt altijd de naam van de site ervoor, bv.
*"Hippocampus: Reservatieaanvraag: za 13 dec 2026, 19:00, 4 pers. – Jan Peeters"*. Zonder onderwerp geldt
`Sites__<sleutel>__Subject` of *"Bericht via &lt;Name&gt;"*.

## Inhoud

| Map | Wat |
|---|---|
| `src/ContactForm.Core` | Alle logica (validatie, Turnstile, Brevo). Alleen .NET 10, geen packages. |
| `src/ContactForm.Functions` | De Azure Function (.NET 10 isolated worker), een dunne laag rond Core. |
| `tests/ContactForm.SelfTest` | Zelftest: `dotnet run --project tests/ContactForm.SelfTest`. |

## Instellingen (app settings van de Function App)

| Naam | Voorbeeld | Uitleg |
|---|---|---|
| `Turnstile__SecretKey` | *(geheim)* | Secret key van de Turnstile-widget (Cloudflare → Turnstile). |
| `Brevo__ApiKey` | *(geheim)* | API-sleutel van Brevo (SMTP & API → API Keys). |
| `Mail__From` | `webformulier@alldirections.be` | Afzender. Moet in Brevo een **geverifieerde afzender** of een geverifieerd domein zijn. |
| `Sites__hippocampus_be__To` | `chef@hippocampus.be` | Vast ontvangstadres. |
| `Sites__hippocampus_be__Name` | `Hippocampus` | Naam in de afzender ("Webformulier Hippocampus"). |
| `Sites__hippocampus_be__Subject` | `Infoaanvraag via website Hippocampus` | Optioneel. |
| `Sites__hippocampus_be__Origins` | `https://www.hippocampus.be,https://hippocampus.be,https://<naam>.azurestaticapps.net` | Optioneel. Als je dit invult, gelden **alleen** deze origins. Handig om op het testadres van de Static Web App te testen. |
| `Sites__hippocampus_be__EmailField` | `Email` | Optioneel. Naam van het e-mailveld (standaard `Email`). |

De **sleutel** van een site is de domeinnaam zonder `www.`, waarin alles behalve letters en cijfers een `_` wordt:
`hippocampus.be` → `hippocampus_be`, `be-happy.be` → `be_happy_be`. App settings op Linux mogen geen `-` bevatten.

Een nieuwe website toevoegen: zet `Sites__<sleutel>__To` (en eventueel `Name`) en voeg de hostname toe
aan de Turnstile-widget. Er hoeft geen code te veranderen.

**Formulieren posten best als `Content-Type: text/plain`** (de body is wel JSON). Dat is een *simple request*:
de browser stuurt dan geen preflight (`OPTIONS`). Op Flex Consumption komt die preflight niet bij de Function
terecht, waardoor een post met `application/json` door de browser geblokkeerd wordt.

**Stel in de Function App geen CORS in** (*API → CORS* leeg laten). De Function zet zelf
`Access-Control-Allow-Origin` op het antwoord, alleen voor origins van geconfigureerde sites. Als je in het
platform CORS instelt, neemt Azure dat over. De Function accepteert alleen `POST`.

## Turnstile (Cloudflare)

1. Cloudflare-dashboard → **Turnstile** → *Add widget*. Naam bijvoorbeeld `Webformulieren All Directions`.
   Modus: *Managed*.
2. Hostnames: `hippocampus.be` (een hostname dekt ook de subdomeinen, zoals www). Voeg later de andere
   sites toe aan dezelfde widget.
3. De **site key** komt in `config.json` van de website. Die is publiek. De **secret key** komt in
   `Turnstile__SecretKey` van de Function App.

Om te testen zonder echte widget bestaan er testsleutels van Cloudflare: site key `1x00000000000000000000AA`
en secret `1x0000000000000000000000000000000AA` (altijd geslaagd).

## Azure aanmaken

Volgens de vaste naamgeving, in `rg-web-prod-weu`, subscription *Betalen naar gebruik*:

1. **Function App** `func-contactform-prod-weu`, hostingplan **Flex Consumption**, runtime **.NET 10 isolated**,
   regio West Europe, instance size 512 MB. Storage account `rgwebprodweua2d3`, Application Insights
   `func-contactform-prod-weu`. Tags `omgeving=prod`, `workload=web`. *(Aangemaakt op 27-11-2026.)*
   Adres (unieke standaardhostname): `https://func-contactform-prod-weu-chbta2hmaze4ddad.westeurope-01.azurewebsites.net`
2. Zet de app settings hierboven (*Settings → Environment variables*).
3. **Publiceren gebeurt automatisch via GitHub Actions** (`.github/workflows/deploy.yml`): bij elke push naar
   `main` die iets in `src/` wijzigt, of manueel via *Actions → Deploy formulier-Function → Run workflow*.
   De workflow draait eerst de zelftest; faalt die, dan wordt er niets gepubliceerd.
   GitHub meldt zich aan zonder wachtwoord (OIDC) met de app-registratie `github-adms-be-deploy`
   (Entra ID, federated credential voor `all-directions/adms.be`, branch `main`), die alleen de rol
   *Website Contributor* op `func-contactform-prod-weu` heeft. Repo-secrets: `AZURE_CLIENT_ID`,
   `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID`. Manueel publiceren vanuit VS Code
   (*Azure Functions: Deploy to Function App*) kan nog altijd, maar is niet nodig.
4. Test: `https://func-contactform-prod-weu-chbta2hmaze4ddad.westeurope-01.azurewebsites.net/api/contact` moet op een `GET` een 404
   geven, en op een `POST` zonder origin `{"ok":false,"code":"unknown_site"}` of `origin_not_allowed`.

## Kosten

Flex Consumption heeft een gratis maandelijks volume. Met een paar formulieren per dag blijft het bij
de opslag van het storage account (cent-niveau). Brevo Free laat 300 mails per dag toe.

## Antwoorden

`{"ok":true,"code":"ok"}` met 200. Anders `ok:false` met onder meer `unknown_site`, `origin_not_allowed` (403),
`captcha_missing` (400), `captcha_failed` of `captcha_host_mismatch` (403), `invalid_email` of
`field_too_long` (400), en `mail_failed` (502). De reden staat ook in de logs (Application Insights / Log stream):
geweigerde formulieren als *Warning*, en bij `mail_failed` een *Error* met de foutmelding van Brevo
(bv. een ongeldige API-sleutel of een niet-geverifieerde afzender). Die details gaan nooit naar de browser.
