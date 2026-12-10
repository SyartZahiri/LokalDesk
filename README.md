<p align="center">
  <img src="docs/bilder/logo.svg" width="96" height="96" alt="">
</p>

<h1 align="center">LokalDesk</h1>

<p align="center">
  Lass jemanden kurz auf deinen PC schauen und mithelfen.<br>
  Direkt im Browser, ohne Installation, ohne Konto.
</p>

<p align="center">
  <img src="docs/bilder/fenster.png" width="640" alt="Das LokalDesk-Fenster mit Link, PIN und QR-Code">
</p>

## Was ist das?

LokalDesk ist eine kleine Windows-App für den Moment, in dem du sagst: «Schau doch schnell selbst.»
Du startest eine einzige `.exe`, schickst einen Link, sagst eine PIN durch, und die andere Person
sieht deinen Bildschirm im Browser und kann Maus und Tastatur bedienen. Wenn du fertig bist,
schliesst du das Fenster, und es ist wieder Ruhe.

- **Nichts installieren.** Bei dir eine Datei, bei der anderen Person nur ein Browser.
- **Bleibt bei dir.** Im WLAN oder LAN läuft alles lokal: keine Cloud, kein Konto.
- **Du entscheidest.** Niemand kommt ohne dein «Erlauben» am PC hinein.
- **Kein Dauerbetrieb.** Kein Autostart, kein Dienst. Fenster zu heisst wirklich zu.

## So geht's

1. `LokalDesk.exe` starten.
2. Den **Link** per Chat oder Mail schicken (oder den QR-Code scannen lassen) und die **PIN** am
   Telefon durchsagen.
3. Die andere Person öffnet den Link und gibt Namen und PIN ein.
4. Bei dir fragt LokalDesk nach. Erst mit **«Erlauben»** geht es los.

<p align="center">
  <img src="docs/bilder/browser.png" width="300" alt="Die Anmeldeseite im Browser">
  &nbsp;&nbsp;
  <img src="docs/bilder/dialog.png" width="420" alt="Die Rückfrage am PC: Erlauben oder Ablehnen">
</p>

## Du behältst die Kontrolle

Solange jemand zugreift, liegt ein hellblauer Rahmen um deinen Bildschirm, und oben steht, wer
gerade steuert.

<p align="center">
  <img src="docs/bilder/banner.png" width="520" alt="Das Banner während einer Sitzung">
</p>

- Beenden mit dem Knopf im Banner, mit **Strg+Alt+F9** oder indem du das Fenster schliesst.
- Sperrst du den PC, endet die Sitzung von selbst.
- Link und PIN gelten genau einmal und höchstens 5 Minuten. Nach 5 falschen PINs ist der Link gesperrt.
- Es kann immer nur eine Person zugreifen, und ein Protokoll zeigt, wer wann da war.

## Auch von unterwegs (wenn du willst)

Normalerweise funktioniert LokalDesk nur im selben Netzwerk. Mit dem Häkchen
**«Über das Internet freigeben»** baut die App einen Tunnel über Cloudflare auf, ganz ohne Konto,
und zeigt einen Link, der von überall funktioniert. Das dauert oft ein bis zwei Minuten, weil die
neue Adresse im Internet erst bekannt werden muss. Die App wartet so lange und zeigt den Link erst,
wenn er wirklich geht. Dafür muss `cloudflared.exe` neben
`LokalDesk.exe` liegen. Dieses Skript holt es von der offiziellen Stelle:

```powershell
.\tools\get-cloudflared.ps1
```

Wichtig zu wissen: Dann laufen Bild und Eingaben über Server von Cloudflare. PIN und deine
Bestätigung bleiben nötig, und die Freigabe ist nach jedem Start wieder aus.

## Selber bauen

Du brauchst Windows 10 oder 11 und das [.NET SDK](https://dotnet.microsoft.com/download) ab Version 8.

Entweder das Skript ausführen:

```powershell
.\build.ps1
```

oder direkt diesen Befehl:

```powershell
dotnet publish src\LokalDesk\LokalDesk.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o publish
```

Beides ergibt dasselbe. Danach liegt die fertige App unter `publish\LokalDesk.exe`.

## Ehrlich gesagt

LokalDesk ist eine erste Version. Das solltest du wissen:

- Im lokalen Netzwerk ist die Verbindung nicht verschlüsselt. Nutze es zu Hause oder im Büro,
  nicht im Hotel-WLAN.
- Die `.exe` ist nicht signiert. Windows warnt beim ersten Start, und mit eingeschaltetem
  Smart App Control startet sie gar nicht.
- Auf sehr hoch aufgelösten Bildschirmen ist das Bild eher gemächlich (rund 10 Bilder pro Sekunde).
- Übertragen wird nur der Hauptmonitor, ohne Ton, ohne Dateien, ohne Zwischenablage.
- Die Internet-Freigabe ist neu. Sie ist mit einem echten Tunnel getestet, aber noch nicht mit
  einem zweiten Gerät von unterwegs.

Alle Details zu Sicherheit, Grenzen, Tests und Aufbau stehen in
[docs/TECHNIK.md](docs/TECHNIK.md).
