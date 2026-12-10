# LokalDesk – Technik, Sicherheit und Grenzen

Die Kurzfassung steht im [README](../README.md). Hier steht alles im Detail.

Fernzugriff auf einen Windows-PC im lokalen Netzwerk (WLAN/LAN). Die andere Person braucht nur
einen Browser und muss nichts installieren. Ohne die zuschaltbare Internet-Freigabe läuft alles
lokal: kein Cloud-Server, kein Konto, keine Daten nach aussen.

LokalDesk ist eine einzelne `.exe` ohne Installation. Sie läuft nur, solange das Fenster offen ist.

## Bedienung

1. `LokalDesk.exe` starten.
2. Beim ersten Start erklärt die App, dass gleich die Windows-Firewall fragt. In der Abfrage
   **«Zulassen»** wählen. Ohne das kann die andere Person den Link nicht öffnen.
3. Falls der PC mehrere Netzwerkadapter hat: oben den Adapter wählen, dessen IP im Link stehen soll.
   Der Server lauscht nur auf dieser einen Adresse.
4. Das Fenster zeigt Link, QR-Code und eine 6-stellige PIN.
   - Den **Link** per Chat oder Mail schicken («Link kopieren») oder den QR-Code scannen lassen.
   - Die **PIN** am Telefon durchsagen. Nicht zusammen mit dem Link verschicken.
5. Die andere Person öffnet den Link im Browser, gibt ihren Namen und die PIN ein.
6. Am PC erscheint: «Max (192.168.1.40) möchte zugreifen». **«Erlauben»** oder **«Ablehnen»** wählen.
   «Erlauben» wird erst nach gut einer Sekunde anklickbar, damit niemand versehentlich zustimmt.
7. Nach «Erlauben» sieht die Person den Bildschirm und steuert Maus und Tastatur.

Während der Sitzung:

- Um den Bildschirm liegt ein hellblauer Rahmen, oben steht das Banner «Max steuert diesen PC».
- Beenden geht auf drei Wegen: Knopf **«Beenden»** im Banner, Knopf **«Sitzung beenden»** im Fenster
  oder der Hotkey **Strg+Alt+F9**. Ist diese Kombination schon von einem anderen Programm belegt,
  nimmt LokalDesk eine andere und zeigt sie im Banner und unten im Fenster an.
- Das Fenster schliessen beendet ebenfalls alles.
- Wird der PC gesperrt (Windows+L) oder der Benutzer gewechselt, endet die Sitzung von selbst.
  Eine Anfrage, die gerade auf deine Antwort wartet, gilt dann als abgelehnt.

Im Browser gibt es eine Leiste mit **Vollbild** und Knöpfen für Tasten, die der Browser selbst
abfängt: **Windows-Taste**, **Alt+Tab**, **Alt+F4**, **Esc**, dazu **Trennen**.

Nach jeder Sitzung, Ablehnung oder abgelaufenen PIN braucht es einen neuen Link
(«Neuen Link erzeugen»). Das Protokoll unten im Fenster zeigt, wer von welcher IP wann angefragt
hat, verbunden und getrennt wurde. Es wird nicht gespeichert und ist nach dem Schliessen weg.

## Sicherheit

| Regel | Umsetzung |
| --- | --- |
| Zufallscode im Link | 144 Bit aus dem Krypto-Zufallsgenerator des Systems, Base64url |
| PIN | 6 Ziffern, gleichverteilt aus demselben Generator |
| PIN gilt einmal | Nach der richtigen Eingabe ist sie verbraucht, egal wie am PC entschieden wird |
| PIN läuft ab | 5 Minuten nach dem Erzeugen |
| Fehlversuche | Nach 5 falschen PINs ist der Link gesperrt, über alle Absender zusammengezählt |
| PIN-Vergleich | In konstanter Zeit (`CryptographicOperations.FixedTimeEquals`) |
| Bestätigung | Ohne «Erlauben» am PC entsteht keine Sitzung. Vorher wird kein Bild aufgenommen und keine Eingabe ausgeführt |
| Eine Person | Eine Einladung führt zu höchstens einer Sitzung, und es gibt immer nur eine Einladung |
| Nach dem Ende | Link und PIN sind wertlos, gedrückte Tasten werden losgelassen |
| Niemand am PC | Sperren des PCs oder Benutzerwechsel beendet die Sitzung und lehnt eine offene Anfrage ab |
| Sichtbarkeit | Rahmen, Banner und Hotkey während der ganzen Sitzung |
| Kein Dauerbetrieb | Kein Autostart, kein Dienst, keine gespeicherten Einstellungen. Mit dem Fenster endet alles |
| Netzwerk | Der Server lauscht nur auf der gewählten IPv4-Adresse und einem zufälligen Port |
| Internet-Freigabe | Aus, bis du sie einschaltest und bestätigst, und bei jedem Start wieder aus. Der Tunnel-Name gilt nur, solange der Tunnel läuft, und nur für das Tunnel-Programm auf diesem PC |
| Browser-Seite | Reines HTML/CSS/JS aus der `.exe`, keine externen Dateien, strenge Content-Security-Policy |
| Fremde Websites | Der WebSocket wird nur von der eigenen Seite angenommen (Origin- und Host-Prüfung) |

## Grenzen der ersten Version

Nicht enthalten:

- **Zugriff über das Internet** gibt es nur über die zuschaltbare Internet-Freigabe (nächster
  Abschnitt). Keine Portweiterleitung am Router einrichten.
- **Dateiübertragung**
- **Zwischenablage**
- **Mehrere Monitore.** Übertragen und gesteuert wird nur der Hauptmonitor.
- **Ton**
- **UAC-Abfragen und Anmeldebildschirm.** Während Windows eine UAC-Abfrage oder den Sperrbildschirm
  zeigt, bleibt das Bild stehen und Eingaben kommen nicht an. Das gilt auch für **Strg+Alt+Entf**.

## Internet-Freigabe (Cloudflare-Tunnel ohne Konto)

Mit dem Häkchen **«Über das Internet freigeben»** startet LokalDesk das Programm `cloudflared` von
Cloudflare als «Quick Tunnel». Dafür braucht es kein Konto. Cloudflare vergibt eine zufällige
Adresse wie `https://stille-wolke-1234.trycloudflare.com`, und das Fenster zeigt Link und QR-Code
mit dieser Adresse. Die Person kann dann von überall zugreifen.

Einrichten: `cloudflared.exe` muss im selben Ordner wie `LokalDesk.exe` liegen. Dieses Skript lädt
es von der offiziellen Stelle (die Releases von Cloudflare auf GitHub) und prüft die Signatur:

```powershell
.\tools\get-cloudflared.ps1
```

Was gleich bleibt: Link-Code, PIN, fünf Fehlversuche, deine Bestätigung am PC, Rahmen, Banner,
Hotkey. Im Dialog steht dann die Internet-Adresse der Person mit dem Zusatz «über Internet».

Was sich ändert und was du wissen musst:

- **Daten verlassen dein Netzwerk.** Bild und Eingaben laufen über Server von Cloudflare. Die
  Strecke ist mit HTTPS verschlüsselt, aber Cloudflare entschlüsselt sie unterwegs und kann sie
  technisch einsehen.
- **Es gelten die Nutzungsbedingungen von Cloudflare** für Tunnel ohne Konto. Cloudflare sagt dazu
  selbst: gedacht zum Ausprobieren, ohne Garantie für die Verfügbarkeit.
- **Die Adresse ist öffentlich erreichbar**, solange der Tunnel läuft. Ohne den Link-Code gibt es
  aber nur eine Fehlerseite, und ohne PIN und deine Bestätigung keinen Zugriff.
- **Ende:** Häkchen entfernen oder LokalDesk schliessen. Windows beendet `cloudflared` zusammen mit
  LokalDesk, auch wenn LokalDesk abstürzt. Wechselst du das Netzwerk, schaltet sich die Freigabe aus.
- LokalDesk lädt `cloudflared` nie selbst herunter und aktualisiert es nicht.
- **Wartezeit beim Einschalten:** `cloudflared` meldet die Adresse nach wenigen Sekunden, im
  Internet auflösbar (DNS) ist sie aber erst später. Gemessen am 10.12.2026: 31 bis 128 Sekunden.
  Ein Link, der in dieser Zeit verschickt wird, führt zu «Seite nicht gefunden». LokalDesk ruft
  die Adresse deshalb selbst von aussen ab und zeigt den Internet-Link erst, wenn die Antwort
  durch den Tunnel zurückkommt. Mit dem Link kommen ein neuer Link-Code und eine neue PIN, damit
  die 5 Minuten nicht schon während des Wartens ablaufen. Bis dahin gilt der Link im Netzwerk.

Stand der Prüfung (10.12.2026, cloudflared 2026.12.0): mit einem echten Tunnel getestet. Die Seite
kam per HTTPS, falsche PIN, richtige PIN und Bestätigung am PC funktionierten, Bild und
Mausbewegung liefen über den Tunnel (rund 7 Bilder pro Sekunde bei 2880×1800). Nach dem Entfernen
des Häkchens war die Verbindung getrennt, `cloudflared` beendet und die Adresse tot. Wird
LokalDesk hart beendet, beendet Windows `cloudflared` mit. Der Lauf lässt sich wiederholen:

```powershell
.\tests\e2e-internet.ps1
```

Achtung: Das Skript schaltet die Freigabe selbst ein und bestätigt die Rückfrage der App.

Noch nicht geprüft: ein echter Browser auf einem zweiten Gerät in einem anderen Netz (der Test
lief von diesem PC aus über Cloudflare und zurück) und die Tastatur über den Tunnel.

## Bekannte Schwächen

- **Im lokalen Netzwerk ist die Verbindung nicht verschlüsselt (HTTP, kein HTTPS).** Wer im selben Netzwerk den Verkehr
  mitlesen kann, sieht PIN, Bildschirm und Tastatureingaben. In einem Netzwerk, dem du nicht
  vertraust (Hotel, Café, grosses Firmennetz), solltest du LokalDesk nicht benutzen. HTTPS würde ein
  Zertifikat brauchen, das der Browser der anderen Person ohne Warnung akzeptiert. Das ist im LAN
  ohne Installation auf der Gegenseite nicht machbar und fehlt deshalb.
- **Die `.exe` ist nicht signiert.** Windows SmartScreen warnt beim ersten Start. Auf PCs mit
  eingeschaltetem **Smart App Control** (Windows 11) wird die App blockiert und startet gar nicht.
  Abhilfe wäre ein Code-Signing-Zertifikat. Ob Smart App Control an ist, steht in
  Windows-Sicherheit unter «App- und Browsersteuerung».
- **Fenster mit Administratorrechten lassen sich nicht steuern.** LokalDesk läuft mit normalen
  Rechten. Windows verwirft dann Eingaben an Programme, die als Administrator laufen (zum Beispiel
  der Task-Manager). Das Bild ist sichtbar, Klicks und Tasten wirken nicht.
- **Ganze Bilder statt Videostrom.** Jede Änderung, auch eine Mausbewegung, überträgt den ganzen
  Bildschirm als JPEG. Im LAN reicht das für Büroarbeit, für Videos oder Spiele nicht. Bildschirme
  mit mehr als 2560 Pixeln Breite werden verkleinert gesendet.
- **Die Bildrate hängt stark von der Auflösung ab.** Die Aufnahme mit GDI kostet pro Bild umso mehr
  Zeit, je mehr Pixel der Bildschirm hat. Gemessen auf dem Entwicklungs-PC (2880×1800, Skalierung
  175 %): 50 bis 90 ms für die Aufnahme und rund 30 ms für Verkleinern und JPEG, im Betrieb etwa
  11 Bilder pro Sekunde. Das Ziel von 15 bis 30 wird dort nicht erreicht. Mit weniger Pixeln geht
  es schneller (bei 1646×1029 gemessen: rund 40 ms pro Bild). Abhilfe wäre die Desktop Duplication API von Windows statt GDI,
  sie passt hinter die vorhandene Schnittstelle `IScreenSource`. Die Zeiten für den eigenen PC zeigt
  `dotnet test tests\LokalDesk.WindowsTests --logger "console;verbosity=detailed"`.
- **Fünf Fehlversuche lassen sich missbrauchen.** Wer den Link kennt, aber nicht die PIN, kann ihn
  mit fünf falschen Eingaben sperren. Dann ist ein neuer Link nötig.
- **Seite neu laden beendet die Sitzung.** Der Link gilt nur einmal.
- **Handy und Tablet:** Antippen und Ziehen funktionieren als Maus. Eine Bildschirmtastatur wird
  nicht eingeblendet, Tippen geht also nur mit angeschlossener Tastatur.
- **Tastaturlayout:** Übertragen wird die Position der Taste, nicht das Zeichen. Es gilt das Layout
  des gesteuerten PCs. Wer auf einer US-Tastatur die Taste rechts neben «T» drückt, bekommt auf
  einem Schweizer PC ein «Z».

## Bauen

Voraussetzung: Windows 10 oder 11 (x64) und das .NET SDK 8 oder neuer.

```powershell
.\build.ps1
```

Das führt die Tests aus und legt danach `publish\LokalDesk.exe` ab (rund 75 MB, .NET ist enthalten,
auf dem Ziel-PC muss nichts installiert sein). Ohne Tests: `.\build.ps1 -SkipTests`.

Der Build-Befehl ohne Skript:

```powershell
dotnet publish src\LokalDesk\LokalDesk.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o publish
```

Tests:

```powershell
dotnet test tests\LokalDesk.Tests\LokalDesk.Tests.csproj
```

```powershell
dotnet test tests\LokalDesk.WindowsTests\LokalDesk.WindowsTests.csproj
```

Die ersten laufen auf jedem System und fassen den PC nicht an (PIN-Logik, Sitzungsverwaltung,
Protokoll, Webserver mit echten WebSockets). Die zweiten brauchen Windows mit Bildschirm
(Aufnahme, JPEG-Kodierung).

Prüflauf mit der fertigen `.exe` (PowerShell 7):

```powershell
.\tests\e2e.ps1
```

Das Skript startet `publish\LokalDesk.exe`, liest Link und PIN aus dem Fenster, meldet sich wie ein
Browser per WebSocket an und bedient die Dialoge der App: falsche und richtige PIN, «Erlauben»,
«Ablehnen», Bild, Maus, Tastatur, Rahmen, Banner, Hotkey, fünf Fehlversuche, Protokoll, Schliessen.
Es verschiebt dabei den Mauszeiger kurz um 40 Pixel und drückt die Tasten F23/F24 sowie den Hotkey.
Der PC muss entsperrt sein, sonst werden Tastatur, Hotkey und Rahmen im Bild ausgelassen.

## Aufbau

```
src/LokalDesk.Core     Regeln ohne Windows-Bezug: Link-Code und PIN, Sitzungsverwaltung,
                       Protokoll, Nachrichtenformat, Tastentabelle, Schnittstellen
src/LokalDesk.Server   Kestrel-Webserver, WebSocket-Ablauf, Browser-Seite (eingebettet)
src/LokalDesk          WPF-Fenster, Bildschirmaufnahme (GDI), JPEG-Kodierung, Eingabe (SendInput),
                       Rahmen, Banner, Hotkey, Start des Tunnels
tests/LokalDesk.Tests          Tests für Core und Server
tests/LokalDesk.WindowsTests   Tests für Aufnahme und Kodierung
tests/e2e.ps1                  Prüflauf mit der fertigen .exe
tests/e2e-internet.ps1         Prüflauf der Internet-Freigabe mit einem echten Tunnel
tools/get-cloudflared.ps1      lädt cloudflared für die Internet-Freigabe
tools/make-icon.ps1            erzeugt das Symbol der App
docs/                          diese Datei und die Bilder fürs README
```

Der ganze Sicherheitszustand steht an einer Stelle: `SessionManager` in `LokalDesk.Core`.

### Transport austauschen (später WebRTC mit H.264)

Bildübertragung und Eingaben laufen über die Schnittstelle `IRemoteTransport`
(`src/LokalDesk.Core/Transport/IRemoteTransport.cs`). Sie bekommt rohe Bilder und liefert
Eingabe-Ereignisse. Kodierung und Flusskontrolle sind Sache der Umsetzung. Heute gibt es eine:
`JpegWebSocketTransport` (ein JPEG pro WebSocket-Nachricht, der Browser bestätigt jedes Bild, ohne
Bestätigung wird nicht neu aufgenommen). Eine WebRTC-Umsetzung würde dieselbe Schnittstelle
erfüllen und in `LanServer.HandleConnectionAsync` an der Stelle erzeugt, wo jetzt
`new JpegWebSocketTransport(...)` steht. Anmeldung, PIN und Bestätigung bleiben dabei unverändert
und dienen dann als Signalisierung.

### Nachrichten zwischen Browser und PC

Text-Nachrichten sind JSON, Bilder sind binär (JPEG).

| Richtung | Nachricht | Bedeutung |
| --- | --- | --- |
| Browser → PC | `{"t":"hello","name":"Max","pin":"123456"}` | Anmeldung |
| PC → Browser | `{"t":"pin_wrong","left":4}` | PIN falsch, verbleibende Versuche |
| PC → Browser | `{"t":"waiting"}` | PIN richtig, warten auf die Bestätigung am PC |
| PC → Browser | `{"t":"denied"}` / `{"t":"invalid"}` | abgelehnt / Link nicht mehr gültig |
| PC → Browser | `{"t":"start"}`, danach binäre Bilder | Sitzung läuft |
| Browser → PC | `{"t":"ack"}` | Bild angezeigt, das nächste darf kommen |
| Browser → PC | `mm`, `md`, `mu`, `mw` | Maus: Position relativ (0 bis 1), Tasten, Rad |
| Browser → PC | `kd`, `ku` mit `c` = `KeyboardEvent.code` | Taste gedrückt / losgelassen |
| Browser → PC | `{"t":"ra"}` | alle Tasten loslassen (Fenster hat den Fokus verloren) |
| beide | `ping` / `pong`, `bye`, `end` | Lebenszeichen und Ende |
