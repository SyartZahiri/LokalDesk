# Prüflauf mit der echten LokalDesk.exe auf diesem PC.
#
# Startet die App, liest Link und PIN per UI-Automation aus dem Fenster, spielt die Browser-Seite
# über einen WebSocket und bedient die Dialoge der App. Dabei wird der Mauszeiger kurz um 40 Pixel
# verschoben und wieder zurückgesetzt, und es werden die Tasten F23/F24 gedrückt, die in keinem
# Programm etwas auslösen. Der Hotkey wird über die Fernsteuerung selbst ausgelöst.
#
# Aufruf (PowerShell 7):   .\tests\e2e.ps1
# Der PC muss entsperrt sein, sonst werden Tastatur, Hotkey und Rahmen im Bild übersprungen:
# Windows nimmt auf dem Sperrbildschirm keine Tastatureingaben von Programmen an.
param([string]$Exe = (Join-Path $PSScriptRoot '..\publish\LokalDesk.exe'))

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
Add-Type @"
using System; using System.Runtime.InteropServices;
public static class W {
  [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
  [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
  [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
  [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
  [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr c);
  static void Aware() { SetThreadDpiAwarenessContext(new IntPtr(-4)); }
  public static int[] Cursor() { Aware(); POINT p; GetCursorPos(out p); return new[] { p.X, p.Y }; }
  public static int[] Screen() { Aware(); return new[] { GetSystemMetrics(0), GetSystemMetrics(1) }; }
  public static bool Down(int vk) { return (GetAsyncKeyState(vk) & 0x8000) != 0; }
}
"@

$script:fails = 0
$script:skipped = 0
function Check([bool]$ok, [string]$what) { if ($ok) { "  ok      $what" } else { $script:fails++; "  FEHLER  $what" } }
function Skip([string]$what) { $script:skipped++; "  ausgel. $what" }

$AE = [System.Windows.Automation.AutomationElement]
$Scope = [System.Windows.Automation.TreeScope]
function Cond($prop, $value) { New-Object System.Windows.Automation.PropertyCondition($prop, $value) }
function Wait-Window([int]$procId, [string]$title, [int]$ms = 10000) {
  $until = [DateTime]::UtcNow.AddMilliseconds($ms)
  while ([DateTime]::UtcNow -lt $until) {
    foreach ($w in $AE::RootElement.FindAll($Scope::Children, (Cond $AE::ProcessIdProperty $procId))) {
      if ($w.Current.Name -like "*$title*") { return $w }
      foreach ($c in $w.FindAll($Scope::Children, (Cond $AE::ControlTypeProperty ([System.Windows.Automation.ControlType]::Window)))) {
        if ($c.Current.Name -like "*$title*") { return $c }
      }
    }
    Start-Sleep -Milliseconds 150
  }
  return $null
}
function ById($root, [string]$id) { $root.FindFirst($Scope::Descendants, (Cond $AE::AutomationIdProperty $id)) }
function ByName($root, [string]$name) { $root.FindFirst($Scope::Descendants, (Cond $AE::NameProperty $name)) }
function Click($el) {
  if (-not $el) { throw 'Bedienelement nicht gefunden.' }
  $el.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}
function Wait-Until([scriptblock]$cond, [int]$ms = 8000) {
  $until = [DateTime]::UtcNow.AddMilliseconds($ms)
  while ([DateTime]::UtcNow -lt $until) { if (& $cond) { return $true }; Start-Sleep -Milliseconds 100 }
  return $false
}
function Read-Link($main) {
  $box = ById $main 'LinkBox'
  if (-not $box) { return '' }
  $box.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value
}
function Read-Pin($main) {
  $el = ById $main 'PinText'
  if (-not $el) { return '' }
  $el.Current.Name -replace '\s', ''
}
function New-Link($main, [string]$old) {
  Click (ByName $main 'Neuen Link erzeugen')
  Wait-Until { $l = Read-Link $main; ($l -like 'http://*') -and ($l -ne $old) } 5000 | Out-Null
  Read-Link $main
}
function Approve([int]$procId) {
  $dlg = Wait-Window $procId 'Zugriff erlauben' 8000
  if (-not $dlg) { throw 'Bestätigungsdialog nicht gefunden.' }
  $allow = ById $dlg 'AllowButton'
  Wait-Until { $allow.Current.IsEnabled } 4000 | Out-Null
  Click $allow
}

# ---------- WebSocket-Hilfen ----------
$NoCancel = [Threading.CancellationToken]::None
function Open-Ws([string]$link) {
  $u = [Uri]$link
  $script:ws = [System.Net.WebSockets.ClientWebSocket]::new()
  $script:ws.Options.SetRequestHeader('Origin', "http://$($u.Authority)")
  $script:ws.ConnectAsync([Uri]"ws://$($u.Authority)$($u.AbsolutePath)/ws", $NoCancel).GetAwaiter().GetResult() | Out-Null
  $script:buf = New-Object byte[] (1MB); $script:ms = New-Object IO.MemoryStream; $script:task = $null
}
function Send-Ws([string]$text) {
  $bytes = [Text.Encoding]::UTF8.GetBytes($text)
  $script:ws.SendAsync([ArraySegment[byte]]::new($bytes), 'Text', $true, $NoCancel).GetAwaiter().GetResult() | Out-Null
}
function Receive-Ws([int]$timeoutMs = 8000) {
  $deadline = [DateTime]::UtcNow.AddMilliseconds($timeoutMs)
  while ($true) {
    if (-not $script:task) { $script:task = $script:ws.ReceiveAsync([ArraySegment[byte]]::new($script:buf), $NoCancel) }
    $left = [int]($deadline - [DateTime]::UtcNow).TotalMilliseconds; if ($left -lt 0) { $left = 0 }
    try { if (-not $script:task.Wait($left)) { return $null } } catch { $script:task = $null; return @{ Type = 'Closed' } }
    $r = $script:task.Result; $script:task = $null
    if ($r.MessageType -eq 'Close') { return @{ Type = 'Close' } }
    $script:ms.Write($script:buf, 0, $r.Count)
    if ($r.EndOfMessage) {
      $data = $script:ms.ToArray(); $script:ms.SetLength(0)
      if ($r.MessageType -eq 'Text') {
        $t = [Text.Encoding]::UTF8.GetString($data)
        if ($t -eq '{"t":"ping"}') { Send-Ws '{"t":"pong"}'; continue }
        return @{ Type = 'Text'; Text = $t }
      }
      return @{ Type = 'Binary'; Data = $data }
    }
  }
}
function Next-Text([int]$ms = 8000) {
  while ($true) {
    $m = Receive-Ws $ms
    if (-not $m) { return '(nichts)' }
    if ($m.Type -eq 'Text') { return $m.Text }
    if ($m.Type -ne 'Binary') { return "($($m.Type))" }
  }
}
function Hello([string]$pin) { Send-Ws ('{"t":"hello","name":"E2E-Test","pin":"' + $pin + '"}') }
function Http-Status([string]$url) {
  try { (Invoke-WebRequest -UseBasicParsing -Uri $url -TimeoutSec 5).StatusCode }
  catch { if ($_.Exception.Response) { [int]$_.Exception.Response.StatusCode } else { -1 } }
}
function Rel([int]$x, [int]$y, $screen) {
  $inv = [Globalization.CultureInfo]::InvariantCulture
  '"x":{0},"y":{1}' -f ((($x + 0.5) / $screen[0]).ToString('0.00000', $inv)), ((($y + 0.5) / $screen[1]).ToString('0.00000', $inv))
}
function Mouse-To([int]$x, [int]$y, $screen) { Send-Ws ('{"t":"mm",' + (Rel $x $y $screen) + '}'); Start-Sleep -Milliseconds 200 }
function Near($p, [int]$x, [int]$y) { ([Math]::Abs($p[0] - $x) -le 1) -and ([Math]::Abs($p[1] - $y) -le 1) }

# ---------- Start ----------
$locked = @(Get-Process LogonUI -ErrorAction SilentlyContinue).Count -gt 0
"== Start ($Exe)"
if ($locked) { "  info    Der PC ist gesperrt: Tastatur, Hotkey und Rahmen im Bild lassen sich so nicht prüfen." }
$proc = Start-Process -FilePath $Exe -PassThru
$main = Wait-Window $proc.Id 'LokalDesk' 20000
Check ($null -ne $main) 'Fenster erscheint'
if (-not $main) { if (-not $proc.HasExited) { $proc | Stop-Process -Force }; exit 1 }

try {
  # Hinweis der App vor der Firewall-Abfrage (nur wenn Windows für diese .exe noch keine Regel hat)
  $hint = Wait-Window $proc.Id 'Hinweis zur Windows-Firewall' 6000
  if ($hint) {
    $text = ($hint.FindAll($Scope::Descendants, (Cond $AE::ControlTypeProperty ([System.Windows.Automation.ControlType]::Text))) | ForEach-Object { $_.Current.Name }) -join ' '
    Check ($text -like '*Windows-Firewall*Zulassen*') "Firewall-Hinweis vor dem Start: «$text»"
    Click (ByName $hint 'OK')
  } else { "  info    kein Firewall-Hinweis (für diese .exe gibt es schon eine Regel)" }

  Check (Wait-Until { (Read-Link $main) -like 'http://*' } 15000) 'Link wird angezeigt'
  $link = Read-Link $main
  $pin = Read-Pin $main
  $u = [Uri]$link
  $token = $u.AbsolutePath.Split('/')[-1]
  Check ($link -match '^http://\d+\.\d+\.\d+\.\d+:\d{5}/s/[A-Za-z0-9_-]{24}$') "Link-Format http://<LAN-IP>:<Port>/s/<24 Zeichen> (Host $($u.Host), Port $($u.Port))"
  Check ($u.Host -ne '127.0.0.1') 'Link nennt eine LAN-Adresse'
  Check ($pin -match '^\d{6}$') 'PIN hat 6 Ziffern'
  Check ($null -ne (ByName $main 'QR-Code mit dem Link')) 'QR-Code-Bild vorhanden'
  Check ((Http-Status $link) -eq 200) 'Seite über den Link erreichbar (200)'
  Check ((Http-Status "http://127.0.0.1:$($u.Port)/s/$token") -eq -1) 'Server lauscht nicht auf 127.0.0.1'
  Check ((Http-Status "$($link)x") -eq 404) 'falscher Code im Link: 404'

  # ---------- Sitzung 1 ----------
  "== Sitzung 1: falsche PIN, richtige PIN, Erlauben, Bild, Maus, Tastatur, Banner"
  Open-Ws $link
  Hello $(if ($pin -eq '000000') { '000001' } else { '000000' })
  Check ((Next-Text) -eq '{"t":"pin_wrong","left":4}') 'falsche PIN wird abgewiesen, 4 Versuche übrig'
  Hello $pin
  Check ((Next-Text) -eq '{"t":"waiting"}') 'richtige PIN: Browser wartet auf Bestätigung'

  $dlg = Wait-Window $proc.Id 'Zugriff erlauben' 8000
  Check ($null -ne $dlg) 'Bestätigungsdialog erscheint'
  $head = (ById $dlg 'ApprovalHeadline').Current.Name
  Check ($head -eq "E2E-Test ($($u.Host)) möchte zugreifen") "Dialogtext: «$head»"
  Check ($null -ne (ByName $dlg 'Gib nur Personen Zugriff, die du kennst.')) 'Hinweis «Gib nur Personen Zugriff, die du kennst.»'
  $allow = ById $dlg 'AllowButton'
  Check (-not $allow.Current.IsEnabled) '«Erlauben» ist anfangs gesperrt'
  Check ($null -eq (Receive-Ws 800)) 'vor dem Erlauben kommt kein Bild'
  Check (Wait-Until { $allow.Current.IsEnabled } 4000) '«Erlauben» wird nach kurzer Zeit freigegeben'
  Click $allow
  Check ((Next-Text) -eq '{"t":"start"}') 'nach «Erlauben» startet die Sitzung'

  $screen = [W]::Screen()
  $first = Receive-Ws 8000
  Check ($first -and $first.Type -eq 'Binary') 'erstes Bild kommt'
  $img = [System.Drawing.Image]::FromStream([IO.MemoryStream]::new($first.Data))
  $scale = $img.Width / $screen[0]
  Check (($scale -in 1, 0.75, 0.5) -and [Math]::Abs($img.Height - $screen[1] * $scale) -le 2) "Bild $($img.Width)x$($img.Height) passt zum Bildschirm $($screen[0])x$($screen[1]) in echten Pixeln ($([Math]::Round($first.Data.Length / 1KB)) KB)"
  $img.Dispose()
  Check ($null -eq (Receive-Ws 700)) 'ohne Bestätigung kommt kein zweites Bild'

  # Maus: zuerst auf die aktuelle Stelle, dann 40/30 Pixel daneben, dann zurück
  $c = [W]::Cursor()
  $bx = if ($c[0] + 40 -lt $screen[0] - 5) { $c[0] + 40 } else { $c[0] - 40 }
  $by = if ($c[1] + 30 -lt $screen[1] - 5) { $c[1] + 30 } else { $c[1] - 30 }
  Mouse-To $c[0] $c[1] $screen
  $p = [W]::Cursor(); Check (Near $p $c[0] $c[1]) "Maus auf dieselbe Stelle: bleibt bei $($c[0]),$($c[1]) (ist $($p[0]),$($p[1]))"
  Mouse-To $bx $by $screen
  $p = [W]::Cursor(); Check (Near $p $bx $by) "Maus versetzt: Ziel $bx,$by (ist $($p[0]),$($p[1]))"
  Mouse-To $c[0] $c[1] $screen

  # Bilder bei bewegtem Zeiger: jedes Bild wird sofort bestätigt. Der Wert ist eine untere Grenze,
  # weil dieser PowerShell-Client selbst langsam ist.
  Send-Ws '{"t":"ack"}'
  $frames = 0; $total = 0; $last = $null; $sw = [Diagnostics.Stopwatch]::StartNew(); $flip = $false
  while ($sw.ElapsedMilliseconds -lt 3000) {
    $flip = -not $flip
    Send-Ws ('{"t":"mm",' + (Rel ($c[0] + $(if ($flip) { 2 } else { 0 })) $c[1] $screen) + '}')
    $m = Receive-Ws 400
    if ($m -and $m.Type -eq 'Binary') { $frames++; $total += $m.Data.Length; $last = $m.Data; Send-Ws '{"t":"ack"}' }
  }
  $fps = [Math]::Round($frames / ($sw.ElapsedMilliseconds / 1000), 1)
  Check ($frames -ge 3) "Bilder fliessen nach jeder Bestätigung weiter: $fps Bilder/s, im Schnitt $([Math]::Round($total / [Math]::Max(1, $frames) / 1KB)) KB pro Bild"
  Mouse-To $c[0] $c[1] $screen

  # Rahmen und Banner
  $banner = Wait-Window $proc.Id 'Sitzung läuft' 5000
  Check ($null -ne $banner) 'Banner-Fenster erscheint'
  $bannerText = if ($banner) { (ById $banner 'BannerText').Current.Name } else { '' }
  Check ($bannerText -eq 'E2E-Test steuert diesen PC') "Bannertext: «$bannerText»"
  $edges = @($AE::RootElement.FindAll($Scope::Children, (Cond $AE::ProcessIdProperty $proc.Id)) | Where-Object { $_.Current.Name -eq 'LokalDesk – Rahmen' })
  Check ($edges.Count -eq 4) "Rahmen: $($edges.Count) Randfenster"
  if ($locked) { Skip 'Rahmen im übertragenen Bild sichtbar (PC gesperrt)' }
  elseif ($last) {
    $bmp = [System.Drawing.Bitmap]::FromStream([IO.MemoryStream]::new($last))
    $px = $bmp.GetPixel(2, [int]($bmp.Height / 2)); $px2 = $bmp.GetPixel([int]($bmp.Width / 3), $bmp.Height - 3)
    $blue = { param($q) ($q.R -lt 140) -and ($q.G -gt 150) -and ($q.G -lt 235) -and ($q.B -gt 200) }
    Check ((& $blue $px) -and (& $blue $px2)) "hellblauer Rahmen ist im übertragenen Bild am linken und unteren Rand zu sehen (RGB $($px.R),$($px.G),$($px.B))"
    $bmp.Dispose()
  }
  $status = (ById $main 'StatusText').Current.Name
  Check ($status -like 'E2E-Test (*) steuert diesen PC.') "Status im Fenster: «$status»"
  Check ((Http-Status $link) -eq 404) 'Link während der Sitzung für niemand anderen nutzbar (404)'

  # Tastatur: F24 löst in keinem Programm etwas aus und lässt sich am Tastenzustand ablesen
  if ($locked) { Skip 'Tastatur: gedrückt, losgelassen, Loslassen beim Sitzungsende (PC gesperrt)' }
  else {
    Send-Ws '{"t":"kd","c":"F24"}'; Start-Sleep -Milliseconds 200
    Check ([W]::Down(0x87)) 'Taste gedrückt kommt am PC an (F24 per Scancode)'
    Send-Ws '{"t":"ku","c":"F24"}'; Start-Sleep -Milliseconds 200
    Check (-not [W]::Down(0x87)) 'Taste losgelassen kommt am PC an'
    Send-Ws '{"t":"kd","c":"F23"}'; Start-Sleep -Milliseconds 200
    Check ([W]::Down(0x86)) 'F23 wird gehalten'
  }

  # Beenden über das Banner (bei entsperrtem PC ist dabei F23 noch gedrückt)
  Click (ById $banner 'BannerEndButton')
  Check ((Next-Text) -eq '{"t":"end","r":"host"}') 'Banner «Beenden»: Browser erfährt das Ende'
  Start-Sleep -Milliseconds 400
  if (-not $locked) { Check (-not [W]::Down(0x86)) 'gehaltene Taste wird beim Sitzungsende losgelassen' }
  $c2 = [W]::Cursor()
  try { Send-Ws ('{"t":"mm",' + (Rel $bx $by $screen) + '}') } catch { }
  Start-Sleep -Milliseconds 300
  $p = [W]::Cursor(); Check (Near $p $c2[0] $c2[1]) 'nach dem Ende wird keine Eingabe mehr ausgeführt'
  Check (Wait-Until { -not (Wait-Window $proc.Id 'Sitzung läuft' 300) } 4000) 'Banner verschwindet'
  Check ((Http-Status $link) -eq 404) 'Link nach der Sitzung wertlos (404)'
  Check (((Read-Link $main) -eq '') -and ((Read-Pin $main) -eq '') -and ($null -ne (ByName $main 'Sitzung beendet'))) 'Link und PIN werden im Fenster nicht mehr gezeigt'

  # ---------- Sitzung 2: Ablehnen ----------
  "== Sitzung 2: neuer Link, Ablehnen"
  $link2 = New-Link $main $link
  Check (($link2 -like 'http://*') -and ($link2 -ne $link)) 'neuer Link erscheint und unterscheidet sich vom alten'
  Open-Ws $link2
  Hello (Read-Pin $main)
  Check ((Next-Text) -eq '{"t":"waiting"}') 'Anfrage wartet'
  $dlg = Wait-Window $proc.Id 'Zugriff erlauben' 8000
  Click (ById $dlg 'DenyButton')
  Check ((Next-Text) -eq '{"t":"denied"}') '«Ablehnen»: Browser bekommt die Absage'
  Check ((Http-Status $link2) -eq 404) 'abgelehnter Link ist wertlos (404)'

  # ---------- Sitzung 3: Hotkey ----------
  "== Sitzung 3: neuer Link, Erlauben, sofort beenden"
  $link3 = New-Link $main $link2
  Open-Ws $link3
  Hello (Read-Pin $main)
  Check ((Next-Text) -eq '{"t":"waiting"}') 'Anfrage wartet'
  Approve $proc.Id
  Check ((Next-Text) -eq '{"t":"start"}') 'Sitzung läuft'
  $footer = ($main.FindAll($Scope::Descendants, (Cond $AE::ControlTypeProperty ([System.Windows.Automation.ControlType]::Text))) | ForEach-Object { $_.Current.Name } | Where-Object { $_ -like 'Sitzung sofort beenden:*' }) -join ''
  "  info    Fusszeile: «$footer»"
  if ((-not $locked) -and ($footer -like '*Strg+Alt+F9*')) {
    # Der Hotkey wird über die Fernsteuerung selbst gedrückt: prüft Tastatur und Hotkey zugleich.
    Send-Ws '{"t":"kd","c":"ControlLeft"}'; Send-Ws '{"t":"kd","c":"AltLeft"}'; Send-Ws '{"t":"kd","c":"F9"}'
    Check ((Next-Text) -eq '{"t":"end","r":"host"}') 'Hotkey Strg+Alt+F9 beendet die Sitzung sofort'
    Start-Sleep -Milliseconds 300
    Check ((-not [W]::Down(0x11)) -and (-not [W]::Down(0x12))) 'Strg und Alt sind danach losgelassen'
  } else {
    Skip 'Hotkey beendet die Sitzung (PC gesperrt oder andere Tastenkombination)'
    Click (ByName $main 'Sitzung beenden')
    Check ((Next-Text) -eq '{"t":"end","r":"host"}') 'Knopf «Sitzung beenden» im Fenster beendet die Sitzung'
  }

  # ---------- Sitzung 4: fünf falsche PINs ----------
  "== Link 4: fünf falsche PINs sperren den Link"
  Wait-Until { $null -ne (ByName $main 'Neuen Link erzeugen') } 4000 | Out-Null
  $link4 = New-Link $main $link3
  $pin4 = Read-Pin $main
  $wrong = if ($pin4 -eq '111111') { '222222' } else { '111111' }
  Open-Ws $link4
  $answers = 1..5 | ForEach-Object { Hello $wrong; Next-Text }
  $expected = (4, 3, 2, 1, 0 | ForEach-Object { '{"t":"pin_wrong","left":' + $_ + '}' }) -join ' '
  Check (($answers -join ' ') -eq $expected) 'fünf falsche PINs zählen von 4 auf 0 herunter'
  $after = Next-Text 3000
  Check (($after -like '{"t":"invalid"*') -or ($after -in '(Close)', '(Closed)')) "danach trennt der Server die Verbindung ($after)"
  Check ((Http-Status $link4) -eq 404) 'gesperrter Link ist wertlos (404)'
  Check ($null -ne (ByName $main 'Link gesperrt')) 'Fenster zeigt «Link gesperrt»'

  # ---------- Protokoll und Schliessen ----------
  "== Protokoll und Schliessen"
  $log = @($main.FindAll($Scope::Descendants, (Cond $AE::ControlTypeProperty ([System.Windows.Automation.ControlType]::ListItem))) | ForEach-Object { $_.Current.Name })
  $log | ForEach-Object { "  log     $_" }
  Check (@($log | Where-Object { $_ -like "*Zugriff erlaubt: E2E-Test ($($u.Host)) ist verbunden.*" }).Count -eq 2) 'Protokoll: zweimal verbunden mit Name und IP'
  Check (@($log | Where-Object { $_ -like '*Getrennt: E2E-Test*' }).Count -eq 2) 'Protokoll: zweimal getrennt'
  Check (@($log | Where-Object { $_ -like '*Zugriff abgelehnt: E2E-Test*' }).Count -eq 1) 'Protokoll: einmal abgelehnt'
  Check (@($log | Where-Object { $_ -like '*Falsche PIN von*' }).Count -eq 6) 'Protokoll: sechs falsche PINs'
  Check (@($log | Where-Object { $_ -match '^\d\d\.\d\d\.\d{4} \d\d:\d\d:\d\d ' }).Count -eq $log.Count) 'Protokoll: jeder Eintrag mit Datum und Uhrzeit'

  $link5 = New-Link $main $link4
  Check ((Http-Status $link5) -eq 200) 'neuer Link ist vor dem Schliessen erreichbar'
  $main.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
  Check ($proc.WaitForExit(10000)) 'App beendet sich nach dem Schliessen des Fensters'
  Check ((Http-Status $link5) -eq -1) 'nach dem Schliessen lauscht nichts mehr'
  Check (@(Get-Process -Id $proc.Id -ErrorAction SilentlyContinue).Count -eq 0) 'der LokalDesk-Prozess ist weg'
}
catch {
  $script:fails++
  "  ABBRUCH $($_.Exception.Message) (Zeile $($_.InvocationInfo.ScriptLineNumber))"
}
finally {
  if (-not $proc.HasExited) { $proc | Stop-Process -Force; "  info    Prozess am Ende zwangsweise beendet" }
}
"== Ergebnis: $script:fails Fehler, $script:skipped ausgelassen"
exit $script:fails
