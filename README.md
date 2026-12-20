# NepHub (Jellyfin-huisplugin)

Eén Jellyfin-serverplugin met allerlei kleine huis-features voor de eigen server. Eén plugin,
één instellingenpagina in het dashboard, per feature een eigen sectie.

- **Plugin-GUID (nooit wijzigen):** `26d9cb8d-d7a1-4fdf-9d61-719c87574950`
- **Gebouwd tegen:** Jellyfin **12.4.0** (`Jellyfin.Controller 12.4.0`, **.NET 10**)
- **Pluginnaam:** `NepHub` is een werknaam. Andere naam: `scripts/rename.sh <Naam>` (zie onderaan).

## Features

| # | Feature | Status |
|---|---------|--------|
| 1 | Streamlimiet | **klaar** (deze versie) |
| 2 | Welkomstberichten | nog te bouwen |
| 3 | User count / statistieken | nog te bouwen |
| 4 | Zelf-registratie met invite-codes | nog te bouwen |

## Projectindeling

```
Jellyfin.Plugin.NepHub/
├─ Plugin.cs                      BasePlugin + IHasWebPages, GUID, naam (geen feature-logica)
├─ PluginServiceRegistrator.cs    meldt per feature een IHostedService aan
├─ Configuration/
│  ├─ PluginConfiguration.cs      één config-klasse, per feature een groep velden (prefix)
│  └─ configPage.html             één pagina, per feature een <fieldset>
└─ Services/
   └─ StreamLimit/                feature 1 (alles van deze feature staat hier)
      ├─ StreamLimitService.cs        IHostedService: events + koppeling met Jellyfin
      ├─ StreamLimitEnforcer.cs       beslislogica en "remmen" (los van Jellyfin, getest)
      └─ LocalNetworkClassifier.cs    lokaal (RFC1918) of extern?
tests/Jellyfin.Plugin.NepHub.Tests/ 82 tests
scripts/package.sh                  bouwt artifacts/ (DLL + zip + checksum)
scripts/rename.sh                   hernoemt de plugin overal
build.yaml                          metadata (JPRM), alleen nodig voor een eigen plugin-repository
.github/workflows/build.yml         CI op ubuntu-latest: build, test, package
```

## Bouwen

Vereist de **.NET 10 SDK** (op je pc of in CI; je Jellyfin-server heeft hem niet nodig).

```bash
dotnet test                 # 82 tests
scripts/package.sh          # maakt artifacts/Jellyfin.Plugin.NepHub.dll + zip + SHA256SUMS
```

Bij elke push draait dezelfde stappen in CI (`.github/workflows/build.yml`) en staat het resultaat
als download bij de run onder *Artifacts*.

## Installeren via manifest (aanbevolen, met updates)

Eenmalig in Jellyfin: **Dashboard → Plugins → Repositories → +** en voeg toe:

```
[https://raw.githubusercontent.com/<eigenaar>/<repo>/main/manifest.json](https://raw.githubusercontent.com/marnix707/happyfin/main/manifest.json)
```

Daarna staat NepHub onder *Catalogus* en toont Jellyfin nieuwe versies als update. Herstart Jellyfin na installeren/updaten.

**Nieuwe versie uitbrengen:** verhoog de versie (zie hieronder, `build.yaml` en csproj), commit, en push een tag:
`git tag v0.2.0.0 && git push origin v0.2.0.0`. De workflow `release.yml` bouwt, test, maakt een GitHub-release met de zip en
voegt de versie (met MD5-checksum) toe aan `manifest.json`. (Handmatig installeren kan ook, zie hieronder.)

## Installeren op de server (handmatig)

Plugin-map op de host: `/opt/appdata/jellyfin/config/plugins/NepHub_<versie>/`.
Er hoeft alleen **`Jellyfin.Plugin.NepHub.dll`** in. De Jellyfin-DLL's levert de server zelf.

Jellyfin zoekt plugins in `<Program data path>/plugins`, niet in de config-map. Controleer dus even dat in
bovenstaande map al andere plugin-mappen staan (bv. `TMDb_...`). Zo niet, kijk dan waar je data-map is:
`docker logs jellyfin 2>&1 | grep "Program data path"` (op de Jellyfin-host), en gebruik `<dat pad>/plugins`.

Op de machine waar je gebouwd hebt (of waar je het artifact hebt gedownload):

```bash
scp artifacts/Jellyfin.Plugin.NepHub.dll root@<jellyfin-host>:/tmp/
```

Op `root@<jellyfin-host>`:

```bash
mkdir -p /opt/appdata/jellyfin/config/plugins/NepHub_0.1.0.0
mv /tmp/Jellyfin.Plugin.NepHub.dll /opt/appdata/jellyfin/config/plugins/NepHub_0.1.0.0/
# Zelfde eigenaar/rechten als de rest van je config (belangrijk bij unprivileged LXC + Docker):
chown -R --reference=/opt/appdata/jellyfin/config/plugins /opt/appdata/jellyfin/config/plugins/NepHub_0.1.0.0
cd /docker/jellyfin && docker compose restart jellyfin
```

Controle op `root@<jellyfin-host>`:

```bash
docker logs jellyfin 2>&1 | grep -i nephub | tail
```

Je moet o.a. zien: `Loaded plugin: "NepHub" "0.1.0.0"` en `Streamlimiet-service gestart`.
Ontbreekt de eerste regel, dan staat de DLL in de verkeerde map (zie hierboven) of is het .NET-/Jellyfin-versie
niet gelijk aan 12.4.
De instellingen staan daarna in het dashboard onder **Plugins → NepHub** (en als menu-item **NepHub** in het zijmenu, onder de kop *Plugins*).

**Updaten:** nieuwe versie = nieuwe map (`NepHub_0.2.0.0`). Verwijder de oude map, anders blijven er twee
versies naast elkaar staan. Je instellingen blijven behouden, want die hangen aan de GUID.

## Feature 1: Streamlimiet

**Wat het doet.** Serverbreed maximaal *X* gelijktijdige streams **van buiten het lokale netwerk**.
Lokale streams (RFC1918) zijn onbeperkt: ze tellen niet mee en worden nooit gestopt. Komt er een
externe stream bij boven de limiet, dan krijgt de **nieuwste** externe stream eerst een melding in
zijn eigen client en wordt daarna gestopt. De oudere streams blijven ongemoeid.

**Wat als lokaal geldt:** `10.0.0.0/8`, `172.16.0.0/12` (ook het Docker-netwerk), `192.168.0.0/16`,
loopback, link-local en IPv6 ULA/loopback/link-local, plus wat je zelf bijzet in
*Extra netwerken* (bv. Tailscale `100.64.0.0/10`: dat is geen RFC1918 en geldt dus als extern,
tenzij je het bijzet).

### Aanbevolen uitrol (drie stappen)

Dit raakt het stoppen van streams, dus de plugin start bewust **veilig**:

1. **Uit.** Direct na installatie doet de plugin niets.
2. **Proefdraaien** (aanvinken: *inschakelen* met *Proefdraaien* nog aan). Er wordt niets gestopt;
   het logboek laat zien wat er zou gebeuren. Per afspeelstart staat er een regel als
   `Playback gestart: gebruiker X, ..., IP 203.0.113.9 => EXTERN (telt mee)`. **Controleer hier dat het IP
   van een kijker van buiten ook als extern wordt gezien** (zie volgende sectie).
3. **Actief** (*Proefdraaien* uitzetten). Pas als stap 2 klopt.

Logboek bekijken op `root@<jellyfin-host>`:

```bash
docker logs -f jellyfin 2>&1 | grep -i nephub
```

### Echte client-IP (let hier goed op)

De plugin kan alleen oordelen over het IP dat **Jellyfin zelf** ziet. Staat Jellyfin achter een reverse
proxy of tunnel (bv. op een externe server), dan is dat IP het adres van de proxy/tunnel, meestal een RFC1918-adres. Elke
externe kijker lijkt dan lokaal en de limiet doet **niets** (dat is de veilige kant om fout te gaan,
maar het werkt dan niet). Oplossing:

- laat de proxy `X-Forwarded-For` meesturen, en
- voeg het adres van de proxy toe in het Jellyfin-dashboard onder **Netwerk → Known proxies**
  (bekende proxy's).

Stap 2 (proefdraaien) is bedoeld om precies dit te controleren.

### Instellingen en de "remmen"

| Instelling | Standaard | Waarom |
|---|---|---|
| Inschakelen | uit | een net geïnstalleerde plugin stopt nooit meteen streams |
| Proefdraaien | aan | eerst zien dat lokaal/extern klopt voordat er iets stopt |
| Max. externe streams | 3 | minimaal 1: een typefout (0/negatief) blokkeert niet álle externe streams |
| Extra lokale netwerken | leeg | bv. `100.64.0.0/10`; te brede ranges (kleiner dan /8, dus ook `0.0.0.0/0`) worden geweigerd en gelogd, anders zou alles "lokaal" worden |
| Melding sturen | aan | kijker snapt waarom de stream stopt |
| Titel/tekst melding | zie pagina | `{limit}` wordt de ingestelde limiet |

Ingebouwd, niet instelbaar (zie `StreamLimitEnforcer.cs`):

- **Maximaal één stop per controle** (elke 5 s en bij elke afspeelstart). Verlaag je de limiet van 5 naar
  1, dan worden de streams één voor één gestopt, niet allemaal tegelijk.
- **Geen dubbele stop.** Na een stop-commando telt die stream 30 s niet meer mee. Anders ziet de volgende
  controle (de client heeft dan vaak nog niet gemeld dat hij stopte) nog een overschrijding en stopt hij
  onterecht een tweede, oudere stream.
- **Maximaal 3 pogingen** per stream. Negeert een client het stop-commando, dan wordt na 3 keer
  opgegeven (met een waarschuwing in het log). Er wordt dan nooit een *oudere* stream gestopt als vervanging.
- **Bij twijfel niet stoppen.** Een sessie zonder (leesbaar) IP wordt als lokaal behandeld.

### Bewuste keuzes en beperkingen

- **Alleen externe streams tellen.** "Serverbreed max. X, lokaal onbeperkt" heb ik gelezen als: de limiet
  geldt voor het aantal externe streams. Zou je liever lokale streams wél meetellen (maar nooit stoppen),
  dan is dat een inhoudelijke wijziging van de telregel in `StreamLimitEnforcer`; geef het aan, dan pas ik dat aan.
- **Gepauzeerde streams tellen mee.** Een gepauzeerde sessie houdt zijn plek vast. Jellyfin stopt zelf
  gepauzeerde sessies na de ingestelde inactiviteitstijd.
- **"Nieuwste" = laatst gestarte afspeelactie.** Start een kijker een volgende aflevering, dan telt dat als
  een nieuwe start.
- **Stoppen kan alleen bij clients die op afstand bestuurbaar zijn** (de officiële clients, die via een
  websocket verbonden zijn). Bij een client zonder die ondersteuning (sommige DLNA-/losse spelers) slikt
  Jellyfin het commando stilzwijgend in. De plugin ziet dat, logt het als waarschuwing en geeft na 3 pogingen op.
  De stream wordt dan niet geforceerd beëindigd.

## Een volgende feature toevoegen

Raak alleen de nieuwe feature aan; bestaande features blijven ongemoeid.

1. Map `Services/<FeatureNaam>/` met een `IHostedService` (en eventueel een los testbare kern, zoals bij de streamlimiet).
2. Eén regel in `PluginServiceRegistrator.cs`: `serviceCollection.AddHostedService<...>();`
3. Velden met eigen prefix in `Configuration/PluginConfiguration.cs`.
4. Eigen `<fieldset>` + load/save-functies in `Configuration/configPage.html`.

## Hernoemen

```bash
scripts/rename.sh MijnNaam     # of een andere naam: letters en cijfers
```

Past namespace, mappen, bestanden en tekst aan. De GUID blijft gelijk. Pluginmap op de server wordt dan
`<NieuweNaam>_<versie>`; verwijder de oude `NepHub_...`-map.

## Versie-specifieke plekken (`LET OP: aanpassen aan 12.4`)

Staat nu allemaal op 12.4, gecontroleerd door te compileren tegen `Jellyfin.Controller 12.4.0`:

- `Jellyfin.Plugin.NepHub.csproj`: `TargetFramework` (`net10.0`) en `Jellyfin.Controller`-versie (`12.4.0`)
- `tests/.../*.Tests.csproj`: dezelfde twee
- `build.yaml`: `targetAbi` en `framework`
- `.github/workflows/build.yml`: `dotnet-version`
- API's waar de feature op leunt: `ISessionManager` (`PlaybackStart`/`PlaybackStopped`, `Sessions`,
  `SendMessageCommand`, `SendPlaystateCommand`) en `IPluginServiceRegistrator.RegisterServices(IServiceCollection, IServerApplicationHost)`

Plugin-versie ophogen: `<Version>`, `<AssemblyVersion>`, `<FileVersion>` in het csproj en `version` in `build.yaml`.

## Veiligheid (publieke repo)

Alles in deze repo is voor iedereen leesbaar, ook de hele git-historie. Daarom:

- **Nooit** in de repo: eigen domeinen, publieke of interne IP's, hostnamen, gebruikersnamen, e-mailadressen, API-sleutels, tokens.
  Gebruik in voorbeelden placeholders (`<jellyfin-host>`, `<eigenaar>`).
- **`scripts/check-private.sh` vóór elke commit.** Zet je eigen lijst (één regex per regel) in `.private-denylist`; dat bestand staat
  in `.gitignore` en hoort er ook te blijven (anders publiceer je de lijst zelf). De CI draait de algemene controle (sleutels, tokens, e-mail).
- **Git-e-mail:** een commit bevat je e-mailadres, ook na later verwijderen. Zet vóór de eerste commit het GitHub-noreply-adres:
  `git config user.email "<id>+<gebruikersnaam>@users.noreply.github.com"` en zet op GitHub *Keep my email addresses private* aan.
  De check faalt als de historie een ander adres bevat.
- **Wat Jellyfin-gebruikers van de plugin lezen:** de plugin stuurt zelf niets naar buiten en bevat geen sleutels; instellingen staan alleen op de eigen server.
- **CI-rechten:** `build.yml` is read-only en gebruikt geen secrets (ook niet bij pull requests van forks). Alleen `release.yml` mag schrijven en draait
  alleen op tags die jij pusht. Zet op GitHub onder *Settings → Actions* dat workflows van forks eerst goedkeuring vragen, en bescherm de tags `v*`.
- Geen secrets, sleutels of tokens in de code; gevoelige waarden komen later uit de instellingenpagina.
- Alle NuGet-pakketten staan op een exacte versie.
- Let op: de owner/repo-naam staat per definitie in de manifest-URL; dat is je GitHub-accountnaam.
