# Insight Token Watcher

LLM quota and balances in the Windows system tray. Hover the tray icon and see at once
which account to use now, which one is getting tight and when a blocked one works again.

![status](https://img.shields.io/badge/platform-Windows-blue)

Supported providers:

| Provider | Data source | Windows shown |
|---|---|---|
| Anthropic (API key or OAuth / setup token) | Rate-limit headers on a minimal `POST /v1/messages` (`max_tokens=1`, Haiku); model-scoped limits from `GET /api/oauth/usage` | 5-hour, 7-day, model weeks (Fable, …) |
| Kimi Code (subscription) | `GET api.kimi.com/coding/v1/usages` (exact ratios from `usages`) | Weekly quota + 5-hour window. The subscription page's monthly total is not part of this API; the app does not use browser sessions. |
| Moonshot / Kimi balance (prepaid) | `GET api.moonshot.ai/v1/users/me/balance` | Balance (no reset) |
| GLM (z.ai / BigModel) | `GET {base}/api/monitor/usage/quota/limit` | Token/credit quotas with reset |
| DeepSeek | `GET api.deepseek.com/user/balance` | Balance (no reset) |
| OpenAI | `GET /v1/organization/costs` (Admin key) or legacy `credit_grants` | Spend 30 d / balance |
| OpenRouter | `GET /api/v1/key` + `GET /api/v1/credits` | Key limit + balance |
| OpenAI-compatible (generic: Groq, Together, Cerebras, …) | `x-ratelimit-*` headers on a minimal `chat/completions` call | Requests/tokens limits |

**UI language: German.** The core library, tests and docs are English; the tray UI
strings are German. PRs for i18n are welcome.

## Install

1. Download `InsightTokenWatcher.exe` from [Releases](../../releases) (or build it, see below)
   and put it anywhere, e.g. `C:\Tools\InsightTokenWatcher\InsightTokenWatcher.exe`. No .NET runtime
   needed (self-contained single file).
2. Start it — the icon appears in the tray (possibly behind the "‹" overflow).
3. Right-click → **Einstellungen** → **Konto hinzufügen** per account:
   - Choose the provider, paste the API key, hit **Verbindung testen**, then **Speichern**.
   - Anthropic: pick **API-Schlüssel** for `sk-ant-api…` keys, **OAuth-Token** for
     subscription setup tokens (`sk-ant-oat…`).
4. Optional: enable "Mit Windows starten" (autostart).

API keys are stored DPAPI-encrypted (`%APPDATA%\InsightTokenWatcher\config.json`,
`LocalMachine` scope) — never in plaintext.

## Install (Linux)

Same app, same engine — Avalonia build for Linux desktops (Ubuntu 22.04+, GNOME/KDE/Xfce).

```bash
# either: .deb package from Releases
sudo dpkg -i insight-token-watcher_2.0.0_amd64.deb

# or: self-contained single binary (no .NET runtime needed)
tar xzf insight-token-watcher-linux-x64.tar.gz
./insight-token-watcher
```

**Fedora / Nobara / RHEL** (rpm-based):

```bash
sudo dnf install ./insight-token-watcher-2.0.0-1.x86_64.rpm
# or distro-independent: the tarball binary above works everywhere
```

- The app appears as a tray icon (StatusNotifier/AppIndicator; on desktops without a
  tray host the popup opens at startup instead and you reach the menu via the popup's
  gear icon).
- Accounts are added in **Einstellungen** exactly like on Windows.
- **`--import accounts.json`** imports accounts headlessly (same format as Windows).
- Optional autostart via **Bei der Anmeldung starten** (`~/.config/autostart/*.desktop`).

Key storage: there is no DPAPI on Linux. Keys are written to
`~/.config/insight-token-watcher/config.json` with mode 0600 (owner-only) and a `v2:`
marker so they never look like DPAPI blobs; the file is never synced by the app itself.
For hardened keyrings you can keep the whole `~/.config` on an encrypted home.

Linux differences: no hover-on-tray (click toggles the popup), the popup anchors at the
bottom-right of the primary screen (drag it anywhere, position is remembered), and
crit notifications use `notify-send` when available.

## Usage

- **Hover the tray icon** → overview of all accounts; **left-click** pins it open.
- **Drag it by its head** to park it anywhere, on any monitor. The position is remembered.
- **All values show what is still free**, on the tray icon too.
- On top: the account to use now, and the next two. What counts is the smallest free share of
  all its limits, so a full week with a used-up Fable limit is not recommended first.
- Below, one line per account in up to four groups:
  - **Wird knapp** (tight): runs dry within 48 hours, or less than 10 % left. Still works.
  - **Unkritisch** (fine)
  - **Nicht messbar** (cannot be measured): the poll fails or the token does not work. The last
    good values stay visible in grey; the line says why ("Token abgelaufen", "Token widerrufen",
    "Token ungültig", "kein Schlüssel").
  - **Gesperrt** (blocked): a general limit is used up, or a prepaid balance is empty. The one
    that works again first is on top.
- **Click a line** to open it: a timeline from now to the reset (light = usable, striped = no
  quota left at the current pace), the reason, all other limits and the time of the measurement.
  **Neu messen** polls the account at once, **Konto bearbeiten** opens its settings.
- **Model limits (Fable):** Claude subscriptions have a separate weekly limit for the Fable
  model. As soon as an account reports one, a second value column appears. A used-up Fable week
  never blocks the account, because every other model still runs on it.
- **Glass (Windows 11 22H2+):** all windows are translucent panes over the blurred desktop.
  Their opacity follows the brightness behind them, so text keeps a contrast of at least 4.5:1.
  For that the app reads the brightness of the screen around the window about once a second (a
  single number; the pixels are not kept). Switch it off under *Einstellungen →
  Glas-Hintergrund*; without transparency effects, in high-contrast mode and in remote sessions
  the windows are opaque anyway. On Linux the windows are blurred on KDE and only slightly
  translucent elsewhere.
- **Tray icon:** the average free share of your Claude weeks. Amber dot: an account gets tight.
  Red dot: one is blocked or cannot be polled.
- One warning when an account gets tight or blocked (can be disabled).

## How the forecast works

Every account is polled on its own interval (default 60 s; slowed to ≤ 5 min while
nothing changes, back to the base rate on the first change). From the samples of the
last 60 minutes the app computes a burn rate (least-squares slope) and projects the
time-to-empty. If that comes before the reset, the line says when ("leer Di 05:14"); if it is
less than 48 hours away, the account moves to **Wird knapp**. A forecast further out is shown,
but is no alarm: it extrapolates the last hour, and one busy hour says little about a week.

Quota resets and balance top-ups are detected and reset the rate calculation.
Balance accounts have no reset; for them the same 48 hours apply.

**Gesperrt** is not a forecast but a fact about now: a general limit stands at 100 % until its
reset, or a prepaid balance cannot pay for requests (DeepSeek reports `is_available: false`;
Moonshot and OpenRouter at or below zero).

## Measurement cost

Anthropic is polled via a minimal request (1 output token, Haiku): ≈ $0.00002 per
poll, i.e. ~2–3 ct/month per account at the 60 s default. All other providers use
free status endpoints.

The model limits of a Claude subscription (Fable) are read every 5 minutes from the
subscription's own usage endpoint, which spends no tokens. Setup tokens
(`claude setup-token`) are not allowed to read it; for those the app sends one
1-token request with the Fable model every 15 minutes instead — the only request that
touches the Fable limit it measures.

In between, the last Fable value is shown again. Two things make the app read it at once: a
general window that was reset (by time, or by hand in claude.ai) and a click on "Neu messen"
or the refresh button — at most every 30 seconds.

## Headless import & CLI

`InsightTokenWatcher.exe --import accounts.json` imports accounts without starting the GUI
(keys are encrypted on the fly). Format:

```json
{
  "accounts": [
    { "name": "Anthropic Main", "provider": "anthropic", "auth": "bearer", "apiKey": "sk-ant-…" },
    { "name": "DeepSeek", "provider": "deepseek", "apiKey": "sk-…" }
  ]
}
```

`provider`: `anthropic` | `kimicode` | `moonshot` | `zai` | `deepseek` | `openai` |
`openrouter` | `genericopenai`;
optional: `auth` (`apikey`/`bearer`), `baseUrlOverride`, `model`, `pollSeconds`, `enabled`.
Accounts are matched by name, so re-importing updates keys in place (e.g. from a
token-rotation job); a running instance reloads the config automatically.

`InsightTokenWatcher.Cli accounts.json` polls once and prints the result (handy for debugging
credentials). On Windows, `InsightTokenWatcher.Cli --app-config` does the same against the
encrypted app config.

`InsightTokenWatcher.exe --render <dir> [--scale 1.5]` renders the overview with synthetic demo
data into PNG files (plus a scroll/update stress check) — useful for UI work without
touching the tray.

## Note on Anthropic OAuth tokens

`claude` OAuth access tokens expire after hours and are rotated by whichever tool
owns the refresh token. Insight Token Watcher deliberately does **not** refresh tokens: the
refresh token belongs to the tool that issued the login, and consuming it elsewhere
would break that tool. When a token expires or is replaced, the account is greyed out with
its last values ("Token abgelaufen" / "Token widerrufen") until a fresh token arrives —
paste one, re-import it, or create a long-lived token once via `claude setup-token`.

## Build

Requires the .NET 8 SDK:

```powershell
.\build.ps1
```

Output: `dist\InsightTokenWatcher.exe` (single-file, self-contained).
Tests (provider parsers + forecast logic):

```powershell
dotnet run --project tests\InsightTokenWatcher.CoreTests
```

## Security & privacy

- Keys never leave the machine except to the provider they belong to; at rest they
  are DPAPI-encrypted (`LocalMachine` scope — any process on the same machine could
  decrypt them; other machines cannot).
- No telemetry, no third-party endpoints.
- The app only ever *reads* quota/balance endpoints; the Anthropic probe is a
  1-token request.

## License

MIT — see [LICENSE](LICENSE). German docs: [README.de.md](README.de.md).
