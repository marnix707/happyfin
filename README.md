# HappyFin (Jellyfin home plugin)

One Jellyfin server plugin that bundles small "home" features for your own server. One plugin, one settings page in
the dashboard, one section per feature. The plugin UI is available in **English and Dutch** (it follows your language).

- **Plugin GUID (never change):** `26d9cb8d-d7a1-4fdf-9d61-719c87574950`
- **Built against:** Jellyfin **12.4.0** (`Jellyfin.Controller 12.4.0`, **.NET 10**)

## Features

| # | Feature | Status |
|---|---------|--------|
| 1 | Stream limit | **done** |
| 2 | Welcome message | **done** |
| 3 | Server announcement ("the server restarts soon") | **done** |
| 4 | User count / statistics | **done** |
| 5 | Accounts: account-sharing hints and inactive accounts | **done** |
| 6 | Subscriptions: access until a date, and a streaming limit per user | **done** |

## Install via the plugin repository (recommended, with updates)

In Jellyfin: **Dashboard → Plugins → Repositories → +** and add:

```
https://raw.githubusercontent.com/marnix707/happyfin/main/manifest.json
```

Then open the **Catalog**, install the plugin and restart Jellyfin. Updates show up as normal plugin updates.

Language: the settings page follows the language of your Jellyfin web client (English or Dutch, otherwise English).
The notification sent to a viewer follows the **server** UI language (Dashboard → General), because Jellyfin does not tell
the server which language a viewer uses. A text you type yourself is sent as typed. Log lines are always English.

## Install manually

The plugin folder on the host is `<Program data path>/plugins/HappyFin_<version>/` and contains only
`Jellyfin.Plugin.HappyFin.dll` (the server provides the Jellyfin DLLs itself). Find your data path with
`docker logs jellyfin 2>&1 | grep "Program data path"`; in a typical Docker setup it is the mounted config folder, and other
plugin folders (for example `TMDb_...`) should already be in there.

```bash
mkdir -p <data path>/plugins/HappyFin_<version>
cp Jellyfin.Plugin.HappyFin.dll <data path>/plugins/HappyFin_<version>/
chown -R --reference=<data path>/plugins <data path>/plugins/HappyFin_<version>   # same owner as the rest (matters with Docker/LXC)
docker compose restart jellyfin
```

Check: `docker logs jellyfin 2>&1 | grep -i happyfin` should show `Loaded plugin: "HappyFin" "<version>"` and
`Stream limit service started`. If the first line is missing, the DLL is in the wrong folder or the Jellyfin/.NET version
is not 12.4. A new version means a new folder; delete the old one. Settings survive because they are tied to the GUID.

Settings: **Dashboard → Plugins → HappyFin** (also in the sidebar under *Plugins*).

## Feature 1: Stream limit

**What it does.** A server-wide maximum of *X* simultaneous streams **from outside the local network**. Local streams
(RFC1918) are unlimited: they do not count and are never stopped. When an external stream pushes the count over the limit,
the **newest** external stream first gets a message in its own client and is then stopped. Older streams are left alone.

**The "we are full" screen.** In the Jellyfin web client (and the TV web apps) the turned-away viewer sees the same styled
card as the welcome message: a short explanation, a list of **who is watching right now** (name, title, device) and a big
close button. The built-in text (English or Dutch, following the viewer's app) says that it is full and suggests asking the
host to upgrade their internet; you can type your own text (with the same formatting as the welcome message) and hide the
list of names. Other apps get a plain pop-up message with the same content. The settings page has a **Preview** button and a
live **Now watching** overview (admins only) showing, per stream, the IP the plugin sees, outside/local and whether the
stream can be controlled.

**What counts as local:** `10.0.0.0/8`, `172.16.0.0/12` (including the Docker network), `192.168.0.0/16`, loopback,
link-local and IPv6 ULA, plus whatever you add under *Extra networks*. Addresses in *Reverse proxy / tunnel addresses*
(see below) are the exception: they always count as **external**.

### Recommended roll-out (three steps)

This touches stopping streams, so the plugin starts **safe**:

1. **Off.** After installing, the plugin does nothing.
2. **Dry run** (enable it, with *Dry run* still checked). Nothing is stopped; the log shows what would happen. For every
   playback start you get a line like `Playback started: user X, ..., IP 203.0.113.9 => EXTERNAL (counts)`.
   **Check here that a viewer from outside is really seen as external** (next section).
3. **Active** (uncheck *Dry run*), only when step 2 looks right.

View the log: `docker logs -f jellyfin 2>&1 | grep -i happyfin`

### Behind a reverse proxy (Pangolin on a VPS): works by default

With Pangolin the viewer connects to the VPS, and Newt carries the traffic through a WireGuard tunnel to your home server.
Jellyfin then often sees only the **tunnel or Docker address** (for example `100.89.x.x` or the Docker gateway `172.x.x.x`),
not the viewer's real IP, and that looks private/local. To keep the limit working out of the box, the setting
*Reverse proxy / tunnel addresses* defaults to `100.64.0.0/10, 172.16.0.0/12, 127.0.0.0/8` (WireGuard/CGNAT, Docker
bridge, loopback). Anything Jellyfin sees from those addresses counts as **external**. This wins over the local ranges.
Real clients on your LAN (for example `192.168.x.x`) still count as local.

- If real local clients also come from one of those ranges (for example Tailscale on `100.64.0.0/10`, or Docker apps on
  `172.x` that really play media), remove that range from the list.
- Too broad ranges (broader than /8, such as `0.0.0.0/0`) are rejected and logged, otherwise your LAN would count as external.
- Even better, so every viewer has their real IP: let the proxy send `X-Forwarded-For` and add the proxy's address under
  **Dashboard → Networking → Known proxies**. The proxy list is then only a safety net.
- Not sure what Jellyfin sees? Leave **Dry run** on. The log shows every stream with the IP and whether it counts as
  EXTERNAL or local; no stream is touched.

### Settings and built-in brakes

| Setting | Default | Why |
|---|---|---|
| Enable | off | a freshly installed plugin never stops streams right away |
| Dry run | on | first see that local/external is detected correctly |
| Max. external streams | 3 | minimum 1: a typo (0/negative) cannot block all external streams |
| Reverse proxy / tunnel addresses | `100.64.0.0/10, 172.16.0.0/12, 127.0.0.0/8` | traffic from these counts as external (Pangolin/Newt, Docker); too broad ranges are rejected |
| Extra local networks | empty | e.g. `10.8.0.0/24`; ranges broader than /8 (including `0.0.0.0/0`) are rejected and logged, otherwise everything would be "local" |
| Send message | on | the viewer understands why the stream stops |
| Message title/text | empty | empty = built-in text; `{limit}` becomes the limit; formatting as in the welcome message |
| Show who is watching | on | the turned-away viewer sees names, titles and devices of the other streams |

Built in, not configurable (see `StreamLimitEnforcer.cs`):

- **At most one stop per check** (every 5 s and on every playback start). Lowering the limit from 5 to 1 stops streams one
  by one, not all at once.
- **No double stop.** After a stop command the stream does not count for 30 s. Otherwise the next check (the client often
  has not reported stopping yet) sees an excess again and wrongly stops a second, older stream.
- **At most 3 attempts** per stream. If a client ignores the stop command the plugin gives up with a warning, and never
  stops an *older* stream instead. After 5 minutes a stream that still plays gets a new round of attempts.
- **No attempts are wasted on a stream that cannot be controlled.** Right after a page refresh the web client has no
  websocket yet; the plugin waits (one log line) and stops the stream as soon as it can be controlled.
- **When in doubt, do not stop.** A session without a readable IP is treated as local.

### Deliberate choices and limitations

- **Only external streams count.** "Server-wide max X, local unlimited" is read as: the limit applies to the number of
  external streams. Counting local streams (but never stopping them) would change the counting rule in `StreamLimitEnforcer`.
- **Paused streams count.** A paused session keeps its slot. Jellyfin itself stops paused sessions after its inactivity threshold.
- **"Newest" = most recently started playback.** Starting the next episode counts as a new start.
- **Only remotely controllable clients can be stopped** (the official clients, connected through a websocket). For others
  (some DLNA/standalone players) Jellyfin silently swallows the command. The plugin notices and logs a warning; it only
  counts an attempt when a command was really sent.

## Feature 2: Welcome message

A welcome screen with a big close button, shown once to each new user the first time they open Jellyfin. It appears in the
**web client and the TV web apps** (Samsung/LG web apps, browsers, phones) and is styled like the **Nebula** theme: it reads
Nebula's CSS variables (`--jt-accent`, `--jt-bg-2`, radius, font, TV focus glow) and falls back to Nebula's colours when no
such theme is active. It is off by default.

- **Easy to hit:** one full-width pill button at the bottom (60 px tall, larger in TV layout), focused automatically, so
  OK/Enter on a remote, a mouse click or a tap closes it. Back/Esc (also the webOS and Tizen Back keys) close it too. Arrow
  keys and Tab cannot move the focus to the app behind it.
- **When to show it** (one drop-down): **Off**; **New users, once** (default when switched on: accounts that already exist
  when the message is first used count as welcomed); **Everyone, once**; or **Always** (every time someone opens the web
  client or logs in, even after closing it before; good for notices that must not be missed). *Show to everyone again* raises
  a revision number so the once-only modes show it again.
- **Shown until it is closed** (once-only modes). It is only marked as read when the user closes it, not when it is shown, so
  it is not lost when someone leaves early. It never interrupts video playback. In *Always* mode nothing is remembered; it
  appears once per page load / login, not on every click in the app.
- **Texts:** empty = built-in text in the language of each viewer's web client (English or Dutch). `{name}` becomes the
  user's name. The settings page has a **Preview** button and a formatting toolbar.
- **Formatting** (a small, safe Markdown): `# Title`, `## Heading`, `### SMALL CAPS HEADING`, `**bold**`, `*italic*`, `` `code` ``,
  `- bullets`, `1. numbered lists`, `> quote`, `---` divider and colours such as `[red]text[/red]`
  (accent, cyan, green, yellow, orange, red, pink, purple, blue, grey, white, or `[#ff8800]`). Everything else, including
  HTML, is shown exactly as typed; there are deliberately no links or images (nothing can be clicked with a TV remote).
  Long texts scroll (Up/Down on a remote) while the close button stays visible. Up to 3000 characters.
- **Safe by construction:** the text is built from DOM elements, never from HTML (tested with hostile input); the user id comes from the login token, so
  nobody can read or change someone else's state; the state is a small JSON file next to the plugin settings.

**How it gets into the web client (important):** Jellyfin has no official hook for plugin JavaScript, so while the feature is
on, the plugin adds one marked `<script>` tag to the web client's `index.html` and removes it again when you switch the
feature off. This is redone at every server start (a Jellyfin update that restores the file is no problem). If the web
folder is read-only (some Docker setups), the log says *"cannot edit the web client's index.html"* and the screen does not
appear; nothing else breaks. Fix: give the Jellyfin process write access to its web folder.

### Native apps (Streamyfin and others)

Apps that do not run the web client cannot draw the styled screen. For those the plugin sends the same message as a
plain-text **`DisplayMessage`** command when the app connects; Streamyfin shows it as a system dialog with an OK button
(checked in Streamyfin's source: `hooks/useWebsockets.ts` handles `DisplayMessage` with `Alert.alert`).

- **Which apps:** the setting *Native apps that get the message as a pop-up* (default `Streamyfin`; comma separated, a part of
  the client name is enough, empty = none). Only list apps that really show server messages; many do not.
- **Same rules as the web screen:** off / new users / everyone / always. The app cannot report that it was closed, so for the
  once-only modes *sent* counts as *seen*. In *Always* mode a session gets it at most once per 30 minutes (apps reconnect often).
- **Formatting becomes plain text:** bold, italic, colours and code markers are dropped, headings and quotes lose their marker,
  lists stay (`• item`, `1. item`), dividers become a thin line. The title is the dialog heading.
- **Language:** the app does not tell the server its language, so the built-in text follows the **server** language
  (Dashboard → General). A text you type yourself is sent as typed.
- **Never while something is playing**, and only to apps that can be controlled remotely (they report this when they connect).

**Not covered:** apps that neither run the web client nor show server messages (check by trying: connect once as a new
user). TV web apps that bundle their own copy of the web client instead of loading it from the server cannot get the script
either; the check is simply whether the screen appears on that TV.

## Feature 3: Server announcement

**What it does.** The admin sends a message to everyone who is online: "the server restarts soon" / "goes offline soon" /
"maintenance", with an optional time ("in about 5 minutes") and the **reason** you type. It is the same card as the welcome
message, in warning colours. Send it from the *Server announcement* tab on the settings page (with a **Preview** button
that shows exactly what viewers will see) and **Withdraw** it again if plans change.

A **default message** is ready to send when you open the tab (Dutch out of the box: *Even herstarten*, "the server may drop
for a moment but is back in 1 minute"). Change the title or text and click **Save as default** to keep your own.

- **This only shows a message.** It never restarts or stops the server itself; you do that yourself.
- Web client and TV web apps show it within a few seconds, in the viewer's language (English or Dutch). A device that
  opens Jellyfin during the next minutes sees it too. Each device sees it once; your own device does not get a pop-up for
  the message you just sent.
- Other clients that can be controlled (for example Streamyfin) get a plain pop-up once. The countdown is plain text there.
- Everything is kept in memory: after a server restart the announcement is gone. Admin only (non-admins get 403).
- Setting *Allow server announcements* (on by default) controls whether the small web script is added to the web client.

## Feature 4: Statistics (user count, plays versus watched, graph builder)

**What it does.** The *Statistics* tab on the settings page (admins only) shows how busy your server is:

- **Right now:** number of accounts, people online (active in the last 10 minutes or playing), people watching, and the
  busiest moment of the last 30 days.
- **Graph builder:** one large graph for the last 7, 14, 30 or 90 days. Pick on the left which values you want to see and
  they are drawn together (a single value is drawn as bars, several as lines; hours get their own axis on the right).
  Hover or tap for the exact numbers of a day, including *the time of day the peak was reached*. **Lock** a graph to keep
  it: a new graph appears below with the values that are still free. Remove or unlock a graph to free its values. Your
  layout is remembered in the browser. The values: plays, watched, watching time, different people, peak of simultaneous
  streams and peak of people online at once (all per day).
- **Last 30 days:** totals, the most active viewers and the most watched titles. A series counts as one title.

**Play versus watched (the YouTube idea).** A **play** is every start. A play only counts as **watched** after real viewing,
which filters out accidental clicks and quick skipping. This copies the split YouTube uses between a view that is merely
started and one that is actually watched. YouTube has never published its exact minimum; the long-standing rule of thumb
among creators is about 30 seconds, and from August 2026 YouTube counts
[a view from the first frame](https://www.tubefilter.com/2026/08/18/youtubes-now-counting-public-views-from-the-first-frame-hoping-inflated-numbers-will-help-creators-negotiate-brand-deals/)
(see also YouTube's own page [How engagement metrics are counted](https://support.google.com/youtube/answer/2991785)).
HappyFin uses the same idea with settings you control:

- *Counts as watched after* N seconds of **active** viewing (default 30; paused time does not count).
- Optionally also *after P % of the runtime* (default off); whichever comes first. Clips shorter than the seconds setting
  count at 90 % of their length.
- Counted once per play, and the same person watching the same item again within 30 minutes is one watched (a play still
  counts), so rewinding or restarting does not inflate the number.

**How it counts.** Every 30 seconds the plugin looks at the sessions, and it follows the start, progress and stop events
of every playback, so the last seconds before stopping count too. Watching time only
counts while something really plays: a paused stream does not add time, and after a stall or a clock jump at most 90 seconds
are credited. It is read-only: it never changes sessions or users. History from before this version has no watched numbers.

**Privacy.** Only totals per day are kept (plays, watched and watching time per person and per title, plus the day's peaks
and the time of day they happened), for 90 days, in `HappyFin.statistics.json` in the plugin configuration folder of your
server. Nothing leaves the server and nothing is committed to the repository. *Delete all statistics* wipes the file;
*Collect statistics* switches counting off.

## Feature 5: Accounts (account sharing and inactive accounts)

**What it does.** The *Accounts* tab (admins only) has two **report-only** lists. The plugin never blocks, disables or deletes
an account; you do that yourself in Dashboard → Users.

- **Account sharing.** Only addresses from *outside* your local network count (the same classification as the stream limit).
  *Playing at once* (strong hint): the account played from two different outside addresses at the same time. *Many addresses*
  (weak hint): the account came from at least N different outside addresses within 7 days (default 4). A new "playing at once"
  sighting is also logged once as a warning in the Jellyfin log.
- **Inactive accounts.** Accounts with no activity (or login) for 30 days or more (configurable), plus accounts that were never
  used. Administrators and disabled accounts are marked.

- **Password not changed.** Jellyfin keeps no creation date and no "password changed" date, so the plugin notes when it
  *first sees* an account (within a minute of creating it) and keeps a short fingerprint of the password hash. If the
  fingerprint changes, the password was changed and the account is safe for good (logging in does not count as a change).
  Setting `What to do`: *Off* (default), *Only show the list*, *Dry run* (the log and the audit list show which accounts
  **would** be deleted) or *Delete accounts automatically* after N days (default 14).
  **Brakes:** off by default; administrators, accounts without a password and ignored names are never touched; accounts that
  already existed when you switched it on (also those made while it was off) are exempt unless you opt in, and then their
  period starts at the moment you opt in; the account is checked again right before deleting;
  and if more than 3 accounts are past the deadline at the same moment, nothing is deleted. Deleting is permanent. Every
  (dry-run) deletion is written to the Jellyfin log and kept in an audit list. If the plugin's file is lost, every account
  counts as "existing" again, which is the safe direction. Start with *Dry run*.

**Honest limits.** This is a hint, not proof: two people in one household share one address (so that is *not* flagged), one
person with a phone and a home connection has two addresses, and IPv6 addresses are grouped per /64 network. Behind a reverse
proxy or tunnel the real addresses are only visible when Jellyfin trusts the forwarded address; if every outside session comes
from the proxy itself, the tab says so instead of showing nothing. You can ignore accounts (for example your own) by name.

**Privacy.** Addresses are kept for 14 days in `HappyFin.accounts.json` (and, for the password watch, a short password-hash fingerprint in `HappyFin.passwords.json`) in the plugin configuration folder of your server.
Nothing leaves the server and nothing is committed to the repository. *Clear sharing history* wipes the file;
*Detect account sharing* switches recording off.

## Feature 6: Subscriptions (access until a date) and Mbps per user

**What it does.** The *Subscriptions* tab (admins only) lists every account. Per account you can add a period (**+1 day,
+1 week, +1 month, +3 months, +1 year**) or pick the exact last day ("access up to and including"). Adding a period counts
from the current end date, or from now when there is none. Changes are applied at once.

**What happens at the end** (setting):

- *No media* (default): the account can still log in, but has no libraries, cannot play or download and gets the message
  **"Your access has ended"**. The server enforces this; playback that is running is stopped.
- *Disable the account*: it cannot log in at all. It only gets the message if it is online at that moment.

Extending the date, removing it or switching *Apply end dates* off gives back **exactly** the rights the account had
before. Nothing is ever deleted. A few days before the end (default 3) the user gets a warning. The web client and TV web
apps show the styled card; other apps that can be controlled get a plain pop-up.

**Brakes.** Accounts without an end date are never touched; administrators cannot get one; the old rights are saved to disk
before anything is changed. Do not edit the rights of a blocked account in the dashboard: they are overwritten when the old
rights are put back. If `HappyFin.subscriptions.json` is lost, blocked accounts stay blocked and you restore them under
Dashboard → Users.

**Streaming limit (Mbps).** This sets Jellyfin's own *internet streaming bitrate limit* of that user. It only counts for
connections from **outside**, so Jellyfin must see the viewer's real address (behind Pangolin: add the proxy under
Dashboard → Networking → Known proxies). Jellyfin transcodes to stay under the limit, so the user needs permission to
transcode and your server needs the power for it. A change counts from the next time something is started.

**Good to know.** The settings tabs are split into sections. Under *Accounts → Passwords*, **Already changed** marks an
account whose password was changed before HappyFin started watching; it is then never removed for that.

## Shared speed (dynamic bitrate)

Under *Stream limit → Shared speed* (off by default) all viewers **outside** your network share one total, for example
45 Mbps. A new stream gets what the running streams leave: nobody watching means up to 45, 10 in use means the next one
gets 35. Settings: total, most per stream (0 = no maximum), least per stream, and what happens when less than that is
left (start at the minimum, or refuse with a message).

HappyFin does this by lowering the maximum bitrate in Jellyfin's own *PlaybackInfo* request; no user settings are
changed. Limits: the speed is fixed when playback starts and running streams never change; a file that does not fit is
transcoded; a player that skips PlaybackInfo and fetches a stream address directly is not limited. Which viewers count as
outside follows the stream limit's *Networks* settings.

## Savings goal

*Savings goal* tab (off by default): an animated progress bar in Jellyfin's top bar, for example for new storage. Clicking it
opens a card with the amount and your text; by default it says to **ask the host for a Tikkie** (a payment request). There
are no payment links and HappyFin never handles money: you note received amounts yourself. Names of givers are only shown
when you switch that on. Link a gift to an account and that user sees their own total in the card and a 💎 on their
user button at the top right. Web client and TV web apps only. Data: `HappyFin.donations.json`.

## Building

Requires the **.NET 10 SDK**.

```bash
dotnet test                 # unit and service tests
scripts/package.sh          # creates artifacts/Jellyfin.Plugin.HappyFin.dll + zip + SHA256SUMS
```

CI (`.github/workflows/build.yml`, ubuntu-latest) runs the same steps on every push and uploads the result as an artifact.

## Releasing (automatic)

Every push to `main` that changes the plugin itself (`Jellyfin.Plugin.HappyFin/**` or `build.yaml`) is released by
`.github/workflows/release.yml`: it builds, tests, runs the privacy check, creates a GitHub release with the zip and adds the
version (with MD5 checksum and the first line of the commit message as changelog) to `manifest.json`. Docs, tests, scripts
and workflow changes do not release; add `[skip release]` to a commit message to skip a release anyway.

**Version numbers stay small.** The base version in the csproj (`<Version>`, `<AssemblyVersion>`, `<FileVersion>`) and in
`build.yaml` is the line you are on, for example `0.1.1.0`. Releases count up in the last number only
(`0.1.1.0`, `0.1.1.1`, `0.1.1.2`, ...), worked out by `scripts/next-version.py` from `manifest.json`; the repository itself keeps
the base version. For a bigger step, raise the base version (for example to `0.2.0.0`) in the csproj and `build.yaml` in the same commit.

Jellyfin installs a new version through its scheduled task *Update plugins* (daily) or by hand under *Plugins → Catalogue*,
and then asks for a restart. No tag has to be pushed; to release without a code change use **Actions → Release → Run workflow**.

## Project layout

```
Jellyfin.Plugin.HappyFin/
├─ Plugin.cs                      BasePlugin + IHasWebPages, GUID, name (no feature logic)
├─ PluginServiceRegistrator.cs    registers one IHostedService per feature
├─ Configuration/                 PluginConfiguration.cs (one class, prefix per feature) + configPage.html (one tab per feature, en/nl)
├─ Localization/Strings.cs        server-side texts (en/nl)
├─ Services/StateFile.cs          reading / writing the small JSON state files
├─ Services/StreamLimit/          feature 1: service (Jellyfin glue), enforcer (decision logic, tested), local-network classifier
├─ Services/Welcome/              feature 2: WelcomeService (who sees it), WelcomeStore (state), WelcomeController (API + script), WebClientInjector + IndexHtmlPatcher, welcome.js,
│                                 WelcomeNativeNotifier + WelcomeMarkup (plain-text pop-up for native apps)
├─ Services/Announcement/         feature 3: message to everyone who is online
├─ Services/Statistics/           feature 4: counting and history
├─ Services/Accounts/             feature 5: sharing hints, inactive accounts, password watch
├─ Services/Subscriptions/        feature 6: access until a date, streaming limit per user
├─ Services/Bandwidth/            shared speed for viewers outside (part of the stream limit)
└─ Services/Donate/               savings goal bar
tests/                            unit tests, plus service tests against a fake ISessionManager
scripts/                          package.sh, update-manifest.py, check-private.sh, rename.sh
build.yaml                        plugin metadata (used for the manifest)
```

## Adding a feature

Touch only the new feature:

1. `Services/<FeatureName>/` with an `IHostedService` and/or a controller (and a separately testable core where it matters).
2. A line in `PluginServiceRegistrator.cs`: `serviceCollection.AddHostedService<...>();` (plus `AddSingleton` for shared services).
3. Fields with their own prefix in `Configuration/PluginConfiguration.cs`.
4. Its own tab, load/save functions and en/nl texts in `Configuration/configPage.html`; server-side texts in `Localization/Strings.cs`.

## Renaming

```bash
scripts/rename.sh MyName      # letters and digits
```

Changes namespace, folders, files and text; the GUID stays the same. The plugin folder on the server becomes `<NewName>_<version>`.

## Version-specific places (`LET OP: aanpassen aan 12.4`)

All currently set to 12.4 and verified by compiling and running against a real Jellyfin 12.4 server:
`TargetFramework` and the `Jellyfin.Controller` version in both csproj files, `targetAbi`/`framework` in `build.yaml`,
`dotnet-version` in the workflows, and the APIs the feature uses (`ISessionManager`: `PlaybackStart`/`PlaybackStopped`,
`Sessions`, `SendMessageCommand`, `SendPlaystateCommand`; `IPluginServiceRegistrator.RegisterServices`; `IServerConfigurationManager.Configuration.UICulture`;
welcome message: `[Authorize]` (the default policy; in 12.4 there is no `DefaultAuthorization` policy), the `Jellyfin-UserId` claim, `IUserManager.GetUsersIds/GetUserById`, `IServerApplicationPaths.WebPath`, `ISessionManager.SessionControllerConnected/CapabilitiesChanged`, `IApplicationPaths.PluginConfigurationsPath`).

## Security and privacy (public repository)

Everything here, including the whole git history, is public. Therefore:

- **Never** commit domains, public or internal IPs, hostnames, usernames, e-mail addresses, API keys or tokens.
  Use placeholders in examples.
- **Run `scripts/check-private.sh` before every commit.** Put your own list (one regex per line) in `.private-denylist`;
  that file is in `.gitignore` and must stay out of the repo, otherwise you publish the list itself. CI runs the generic
  checks (keys, tokens, e-mail addresses).
- **Git e-mail:** a commit contains your e-mail address, even after later deletion. Use the GitHub noreply address
  (`git config user.email "<id>+<username>@users.noreply.github.com"`), enable *Keep my email addresses private* and
  *Block command line pushes that expose my email*. The check fails if the history contains any other address.
- The plugin sends nothing to the outside world and contains no keys; settings live only on your own server. The one file it
  touches outside its own folder is the web client's `index.html` (one marked script tag, only while a feature that needs it is on: welcome message, stream limit notices or announcements).
- **CI permissions:** `build.yml` is read-only and uses no secrets (also for pull requests from forks). Only `release.yml`
  can write, and only runs on pushes to `main` (which only you can make) or when you start it by hand. In GitHub *Settings → Actions*, require approval for workflows from forks.
- All NuGet packages are pinned to an exact version.

