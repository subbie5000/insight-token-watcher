# Insight Token Watcher

LLM-Kontostände und Quota-Fenster im Windows-System-Tray. Mouse-over auf das Tray-Icon zeigt
sofort, welches Konto du jetzt am besten nimmst, welches knapp wird und wann ein gesperrtes
wieder geht.

## Unterstützte Anbieter

| Anbieter | Datenquelle | Fenster |
|---|---|---|
| Anthropic (API-Key oder OAuth/Setup-Token) | Rate-Limit-Header auf einem Mini-Call (`max_tokens=1`, Haiku); Modell-Limits aus `GET /api/oauth/usage` | 5-Std-, 7-Tage-Fenster, Modell-Wochen (Fable, …) |
| Kimi Code (Abo) | `GET api.kimi.com/coding/v1/usages` (exakte Anteile aus `usages`) | Wochenkontingent + 5-Std-Fenster. Die monatliche Gesamtnutzung der Abo-Seite steckt nicht in dieser API; die App nutzt keine Browser-Sessions. |
| Moonshot / Kimi Guthaben (Prepaid) | `GET api.moonshot.ai/v1/users/me/balance` | Guthaben (kein Reset) |
| GLM / z.ai / BigModel | `GET {base}/api/monitor/usage/quota/limit` | Token-/Credit-Kontingente mit Reset |
| DeepSeek | `GET api.deepseek.com/user/balance` | Guthaben (kein Reset) |
| OpenAI | `GET /v1/organization/costs` (Admin-Key) oder Legacy `credit_grants` | Ausgaben 30 d / Guthaben |
| OpenRouter | `GET /api/v1/key` + `GET /api/v1/credits` | Key-Limit + Guthaben |
| OpenAI-kompatibel (generisch: Groq, Together, Cerebras, …) | `x-ratelimit-*`-Header eines Mini-`chat/completions`-Calls | Requests-/Token-Limits |

## Installation

1. `InsightTokenWatcher.exe` irgendwo ablegen, z. B. `C:\Tools\InsightTokenWatcher\InsightTokenWatcher.exe`.
2. Starten – das Icon erscheint im Tray (ggf. im Überlauf-Menü „^“).
3. Rechtsklick → **Einstellungen** → **Konto hinzufügen**, je Konto:
   - Name frei wählbar (z. B. „Claude Firma“, „Claude privat“, …)
   - Anbieter wählen, Schlüssel einfügen
   - Bei Anthropic den **Zugang** wählen: `API-Schlüssel` für `sk-ant-api…`,
     `OAuth-Token` für Setup-Tokens eines Abos (`sk-ant-oat…`)
   - **Verbindung testen** prüft sofort, ob Daten kommen, **Speichern** legt das Konto an.
4. „Mit Windows starten“ aktiviert Autostart.

Die API-Schlüssel liegen DPAPI-verschlüsselt (pro Windows-Benutzer) in
`%APPDATA%\InsightTokenWatcher\config.json` – im Klartext sind sie nirgends.

## Installation (Linux)

Dieselbe App, dieselbe Mess-Engine – Avalonia-Build für Linux (Ubuntu 22.04+, GNOME/KDE/Xfce):

```bash
# entweder: .deb-Paket aus den Releases
sudo dpkg -i insight-token-watcher_2.0.0_amd64.deb

# oder: selbstständiges Einzel-Binary (keine .NET-Runtime nötig)
tar xzf insight-token-watcher-linux-x64.tar.gz
./insight-token-watcher
```

**Fedora / Nobara / RHEL** (rpm-basiert):

```bash
sudo dnf install ./insight-token-watcher-2.0.0-1.x86_64.rpm
# oder distro-unabhängig: das tar.gz-Binary von oben läuft überall
```

- Tray-Icon per StatusNotifier/AppIndicator; auf Desktops ohne Tray öffnet sich das
  Popup beim Start, das Menü erreicht man dann über das Zahnrad im Popup.
- Konten wie unter Windows unter **Einstellungen** anlegen; `--import accounts.json`
  importiert headless (gleiches Format wie Windows).
- Autostart über „Bei der Anmeldung starten“ (`~/.config/autostart/*.desktop`).

Schlüssel auf Linux: Es gibt kein DPAPI. Die Keys liegen in
`~/.config/insight-token-watcher/config.json` mit Rechten 0600 (nur der Besitzer) und
einem `v2:`-Marker – die App synct sie nie irgendwohin. Wer es härter will, hält
`~/.config` auf einem verschlüsselten Home.

Unterschiede zu Windows: kein Hover aufs Tray (Klick schaltet das Popup um), das Popup
verankert sich unten rechts (per Titel ziehbar, Position wird gemerkt), Warnmeldungen
kommen über `notify-send`, sofern installiert.

## Bedienung

- **Mouse-over aufs Tray-Icon** → Übersicht aller Konten; **Linksklick** heftet sie an.
- **Am Kopf ziehen** → an beliebiger Stelle auf beliebigem Monitor parken. Die Position bleibt
  gespeichert.
- **Alle Werte zeigen, was noch frei ist**, auch das Tray-Icon.
- Oben steht das Konto, das du jetzt am besten nimmst, dazu die nächsten zwei. Es zählt der
  kleinste freie Anteil aller Limits: Eine volle Woche mit aufgebrauchtem Fable-Limit steht
  deshalb nicht vorn.
- Darunter eine Zeile je Konto, in bis zu vier Gruppen:
  - **Wird knapp**: läuft innerhalb von 48 Stunden leer oder hat weniger als 10 % übrig.
    Funktioniert noch.
  - **Unkritisch**
  - **Nicht messbar**: Die Abfrage schlägt fehl oder der Token funktioniert nicht. Die letzten
    guten Werte bleiben grau stehen, die Zeile nennt den Grund („Token abgelaufen“, „Token
    widerrufen“, „Token ungültig“, „kein Schlüssel“).
  - **Gesperrt**: Ein allgemeines Limit ist erreicht oder das Guthaben ist leer. Das Konto, das
    als Nächstes wieder geht, steht oben.
- **Klick auf eine Zeile** klappt sie auf: Zeitleiste von jetzt bis zum Reset (hell = nutzbar,
  schraffiert = bei diesem Tempo leer), der Grund, alle weiteren Limits und die Uhrzeit der
  Messung. **Neu messen** fragt das Konto sofort ab, **Konto bearbeiten** öffnet seine
  Einstellungen.
- **Modell-Limit (Fable):** Claude-Abos haben für das Fable-Modell ein eigenes Wochenlimit.
  Sobald ein Konto eins meldet, erscheint eine zweite Wertspalte. Eine aufgebrauchte
  Fable-Woche sperrt das Konto nie, weil alle anderen Modelle weiterlaufen.
- **Glas (Windows 11 22H2+):** Alle Fenster liegen als durchscheinende Scheiben über dem
  verschwommenen Desktop. Die Deckkraft folgt der Helligkeit dahinter, damit Text mindestens
  4,5:1 Kontrast behält. Dafür liest die App etwa einmal pro Sekunde die Helligkeit des
  Bildschirms rund um das Fenster (eine Zahl; die Pixel werden nicht aufbewahrt). Abschaltbar
  unter *Einstellungen → Glas-Hintergrund*; ohne Transparenzeffekte, im Hochkontrast-Modus und
  in Remote-Sitzungen sind die Fenster ohnehin deckend. Unter Linux gibt es die Unschärfe auf
  KDE, sonst sind die Fenster nur leicht durchscheinend.
- **Tray-Icon:** durchschnittlich freier Anteil deiner Claude-Wochen. Oranger Punkt: Ein Konto
  wird knapp. Roter Punkt: Eins ist gesperrt oder nicht abfragbar.
- Eine Warnung, sobald ein Konto knapp wird oder gesperrt ist (abschaltbar).

## Wie die Prognose funktioniert

Der Stand wird je Konto regelmäßig abgefragt (Standard: alle 60 Sekunden). Aus der letzten
Stunde (einstellbar) berechnet die App die Verbrauchsrate (lineare Regression) und daraus, wann
das Kontingent leer ist. Liegt das vor dem Reset, nennt die Zeile den Zeitpunkt („leer Di
05:14“). Ist er weniger als 48 Stunden entfernt, rückt das Konto zu **Wird knapp**. Eine
Prognose weiter in der Zukunft wird gezeigt, ist aber kein Alarm: Sie rechnet eine Stunde hoch,
und eine arbeitsreiche Stunde sagt wenig über eine Woche.

Quota-Resets und Guthaben-Aufladungen werden erkannt und setzen die Berechnung zurück. Guthaben
hat keinen Reset, dort gelten dieselben 48 Stunden.

**Gesperrt** ist keine Prognose, sondern der Stand jetzt: Ein allgemeines Limit steht bis zum
Reset bei 100 %, oder ein Prepaid-Guthaben kann keine Anfragen mehr bezahlen (DeepSeek meldet
`is_available: false`; Moonshot und OpenRouter bei null oder darunter).

## Kosten der Messung

Anthropic wird über einen Mini-Request (1 Output-Token, Haiku) abgefragt:
≈ 0,00002 $ pro Abfrage, also ~2–3 Cent/Monat je Konto bei 60-s-Intervall.
Die anderen Anbieter lesen reine Status-Endpunkte (kostenlos).

Das Fable-Limit eines Claude-Abos wird alle 5 Minuten aus dem Usage-Endpunkt des Abos
gelesen – das kostet keine Tokens. Setup-Tokens (`claude setup-token`) dürfen ihn nicht
lesen; für sie sendet die App stattdessen alle 15 Minuten eine 1-Token-Anfrage mit dem
Fable-Modell – die einzige Anfrage, die das gemessene Fable-Limit selbst berührt.

Dazwischen zeigt die App den letzten Fable-Wert weiter. Sofort neu gelesen wird er, wenn ein
allgemeines Fenster zurückgesetzt wurde (durch Zeitablauf oder von Hand in claude.ai) und bei
einem Klick auf „Neu messen“ oder den Aktualisieren-Knopf, höchstens alle 30 Sekunden.

## Build aus dem Quellcode

Voraussetzung: .NET 8 SDK. Dann:

```powershell
.\build.ps1
```

Ergebnis: `dist\InsightTokenWatcher.exe` (single-file, self-contained – keine Runtime nötig).
Tests (Provider-Parser + Prognose-Logik): `dotnet run --project tests\InsightTokenWatcher.CoreTests`
