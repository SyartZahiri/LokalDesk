# Prüflauf der Internet-Freigabe mit einem echten Cloudflare-Tunnel.
#
# ACHTUNG: Das Skript schaltet in LokalDesk «Über das Internet freigeben» ein und bestätigt die
# Rückfrage der App. Damit ist dein PC für die Dauer des Laufs (rund eine Minute) über eine
# zufällige trycloudflare.com-Adresse erreichbar, und es gelten die Nutzungsbedingungen von
# Cloudflare für Tunnel ohne Konto. Starte es nur, wenn du das willst.
#
# Es meldet sich über den Tunnel an (falsche und richtige PIN), erlaubt den Zugriff, prüft Bild und
# Maus, schaltet die Freigabe wieder ab und prüft, dass danach kein cloudflared mehr läuft, auch
# wenn LokalDesk hart beendet wird. Deine öffentliche IP-Adresse wird nicht ausgegeben.
#
# Aufruf (PowerShell 7):   .\tests\e2e-internet.ps1
param([string]$Exe = (Join-Path $PSScriptRoot '..\publish\LokalDesk.exe'))

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
Add-Type @"
using System; using System.Runtime.InteropServices;
public static class W2 {
  [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
  [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
  [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
  [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr c);
  [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
  static void Aware() { SetThreadDpiAwarenessContext(new IntPtr(-4)); }
  public static int[] Cursor() { Aware(); POINT p; GetCursorPos(out p); return new[] { p.X, p.Y }; }
  public static int[] Screen() { Aware(); return new[] { GetSystemMetrics(0), GetSystemMetrics(1) }; }
}
"@

$script:fails = 0
function Check([bool]$ok, [string]$what) { if ($ok) { "  ok      $what" } else { $script:fails++; "  FEHLER  $what" } }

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
function Click($el) {
  if (-not $el) { throw 'Bedienelement nicht gefunden.' }
  $el.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}
function Toggle($el) { $el.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle() }
function Wait-Until([scriptblock]$cond, [int]$ms = 8000) {
  $until = [DateTime]::UtcNow.AddMilliseconds($ms)
  while ([DateTime]::UtcNow -lt $until) { if (& $cond) { return $true }; Start-Sleep -Milliseconds 200 }
  return $false
}
function Read-Link($main) {
  $box = ById $main 'LinkBox'
  if (-not $box) { return '' }
  $box.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value
}
function Read-Pin($main) { $el = ById $main 'PinText'; if ($el) { $el.Current.Name -replace '\s', '' } else { '' } }
function Internet-Text($main) { (ById $main 'InternetText').Current.Name }
function Http-Status([string]$url) {
  try { (Invoke-WebRequest -UseBasicParsing -Uri $url -TimeoutSec 15).StatusCode }
  catch { if ($_.Exception.Response) { [int]$_.Exception.Response.StatusCode } else { -1 } }
}
function Start-App {
  $p = Start-Process -FilePath $Exe -PassThru
  $m = Wait-Window $p.Id 'LokalDesk' 20000
  if (-not $m) { if (-not $p.HasExited) { $p | Stop-Process -Force }; throw 'Fenster nicht gefunden.' }
  if (Wait-Window $p.Id 'Hinweis zur Windows-Firewall' 3000) { $p | Stop-Process -Force; throw 'Firewall-Hinweis offen: LokalDesk zuerst einmal von Hand starten.' }
  if (-not (Wait-Until { (Read-Link $m) -like 'http://*' } 15000)) { $p | Stop-Process -Force; throw 'Kein Link.' }
  $p, $m
}
function Enable-Internet([int]$procId, $main) {
  Toggle (ById $main 'InternetBox')
  $ask = Wait-Window $procId 'Internet-Freigabe' 8000
  if (-not $ask) { throw 'Rückfrage zur Internet-Freigabe nicht erschienen.' }
  # «Ja» der Rückfrage. Bei gesperrtem PC bietet Windows den Knopf nicht als Knopf an, dann
  # bekommt der Dialog die Antwort direkt (WM_COMMAND mit IDYES).
  try { Click (ById $ask '6') }
  catch { [W2]::PostMessage([IntPtr]$ask.Current.NativeWindowHandle, 0x0111, [IntPtr]6, [IntPtr]::Zero) | Out-Null }
}
function Tunnel-Processes { @(Get-Process cloudflared -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq (Join-Path (Split-Path (Resolve-Path $Exe)) 'cloudflared.exe') }) }

# ---------- WebSocket ----------
$NoCancel = [Threading.CancellationToken]::None
function Open-Ws([string]$link) {
  $u = [Uri]$link
  $script:ws = [System.Net.WebSockets.ClientWebSocket]::new()
  $script:ws.Options.SetRequestHeader('Origin', "https://$($u.Authority)")
  $script:ws.ConnectAsync([Uri]"wss://$($u.Authority)$($u.AbsolutePath)/ws", $NoCancel).GetAwaiter().GetResult() | Out-Null
  $script:buf = New-Object byte[] (1MB); $script:ms = New-Object IO.MemoryStream; $script:task = $null
}
function Send-Ws([string]$text) {
  $bytes = [Text.Encoding]::UTF8.GetBytes($text)
  $script:ws.SendAsync([ArraySegment[byte]]::new($bytes), 'Text', $true, $NoCancel).GetAwaiter().GetResult() | Out-Null
}
function Receive-Ws([int]$timeoutMs = 15000) {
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
function Next-Text([int]$ms = 15000) {
  while ($true) {
    $m = Receive-Ws $ms
    if (-not $m) { return '(nichts)' }
    if ($m.Type -eq 'Text') { return $m.Text }
    if ($m.Type -ne 'Binary') { return "($($m.Type))" }
  }
}
function Hello([string]$pin) { Send-Ws ('{"t":"hello","name":"Tunnel-Test","pin":"' + $pin + '"}') }
function Rel([int]$x, [int]$y, $screen) {
  $inv = [Globalization.CultureInfo]::InvariantCulture
  '"x":{0},"y":{1}' -f ((($x + 0.5) / $screen[0]).ToString('0.00000', $inv)), ((($y + 0.5) / $screen[1]).ToString('0.00000', $inv))
}

if (-not (Test-Path (Join-Path (Split-Path $Exe) 'cloudflared.exe'))) { throw 'cloudflared.exe fehlt neben LokalDesk.exe. Zuerst .\tools\get-cloudflared.ps1 ausführen.' }

# ---------- Lauf 1: Tunnel, Sitzung, Abschalten ----------
"== Tunnel aufbauen"
$proc, $main = Start-App
try {
  $lanLink = Read-Link $main
  Check ((Internet-Text $main) -like 'Aus.*') "Freigabe ist beim Start aus: «$(Internet-Text $main)»"
  Check ((Tunnel-Processes).Count -eq 0) 'vor dem Einschalten läuft kein cloudflared'
  Enable-Internet $proc.Id $main
  Check (Wait-Until { (Internet-Text $main) -like 'Tunnel steht.*' -or (Internet-Text $main) -like 'An: *' } 45000) 'Tunnel steht, die App wartet, bis die Adresse im Internet bekannt ist'
  Check ((Read-Link $main) -eq $lanLink) 'solange zeigt das Fenster weiter den Link im lokalen Netzwerk'
  $sw0 = [Diagnostics.Stopwatch]::StartNew()
  # Cloudflare braucht für eine frische Adresse oft 1 bis 2 Minuten.
  Check (Wait-Until { (Internet-Text $main) -like 'An: erreichbar unter *' } 300000) "Adresse erreichbar nach $([Math]::Round($sw0.Elapsed.TotalSeconds)) s: «$(Internet-Text $main)»"
  $link = Read-Link $main
  $u = [Uri]$link
  Check ($link -match '^https://[a-z0-9-]+\.trycloudflare\.com/s/[A-Za-z0-9_-]{24}$') "Fenster zeigt den Internet-Link ($($u.Host))"
  Check ((Tunnel-Processes).Count -eq 1) 'genau ein cloudflared läuft'

  "== Seite über das Internet"
  # Eine frische Adresse braucht manchmal einige Sekunden, bis sie überall bekannt ist.
  Check ((Http-Status $link) -eq 200) 'Seite über den Tunnel sofort erreichbar, sobald der Link gezeigt wird (200, HTTPS)'
  Check ((Read-Link $main) -ne $lanLink.Replace('http://', 'https://') -and ([Uri]$link).AbsolutePath -ne ([Uri]$lanLink).AbsolutePath) 'mit dem Internet-Link kamen ein frischer Link-Code und eine frische PIN'
  $lanLink = "http://$(([Uri]$lanLink).Authority)$($u.AbsolutePath)"
  $page = Invoke-WebRequest -UseBasicParsing -Uri $link -TimeoutSec 15
  $csp = "$($page.Headers['Content-Security-Policy'])"
  Check ($csp -like "*connect-src wss://$($u.Host);*") 'Seite erlaubt nur den verschlüsselten WebSocket zum Tunnel'
  Check ((Http-Status "$($link)x") -eq 404) 'falscher Code über den Tunnel: 404'
  Check ((Http-Status "https://$($u.Host)/") -eq 404) 'Startseite des Tunnels: 404, verrät nichts'
  Check ((Http-Status $lanLink) -eq 200) 'der Link im lokalen Netzwerk geht weiterhin'

  "== Sitzung über das Internet"
  Open-Ws $link
  $pin = Read-Pin $main
  Hello $(if ($pin -eq '000000') { '000001' } else { '000000' })
  Check ((Next-Text) -eq '{"t":"pin_wrong","left":4}') 'falsche PIN wird auch über den Tunnel abgewiesen'
  Hello $pin
  Check ((Next-Text) -eq '{"t":"waiting"}') 'richtige PIN: wartet auf Bestätigung am PC'
  $dlg = Wait-Window $proc.Id 'Zugriff erlauben' 8000
  $head = if ($dlg) { (ById $dlg 'ApprovalHeadline').Current.Name } else { '' }
  Check ($head -match '^Tunnel-Test \([0-9a-fA-F.:]+ über Internet\) möchte zugreifen$') 'Dialog nennt die Internet-Adresse mit dem Zusatz «über Internet»'
  Check ($null -eq (Receive-Ws 800)) 'vor dem Erlauben kommt kein Bild'
  $allow = ById $dlg 'AllowButton'
  Wait-Until { $allow.Current.IsEnabled } 4000 | Out-Null
  Click $allow
  Check ((Next-Text) -eq '{"t":"start"}') 'nach «Erlauben» startet die Sitzung'
  $screen = [W2]::Screen()
  $first = Receive-Ws 15000
  Check ($first -and $first.Type -eq 'Binary') 'erstes Bild kommt über den Tunnel'
  if ($first -and $first.Type -eq 'Binary') {
    $img = [System.Drawing.Image]::FromStream([IO.MemoryStream]::new($first.Data))
    Check ($img.Width -ge 800) "Bild $($img.Width)x$($img.Height), $([Math]::Round($first.Data.Length / 1KB)) KB"
    $img.Dispose()
  }
  $c = [W2]::Cursor()
  $bx = if ($c[0] + 40 -lt $screen[0] - 5) { $c[0] + 40 } else { $c[0] - 40 }
  Send-Ws ('{"t":"mm",' + (Rel $bx $c[1] $screen) + '}'); Start-Sleep -Milliseconds 800
  $p = [W2]::Cursor(); Check ([Math]::Abs($p[0] - $bx) -le 1) 'Mausbewegung kommt über den Tunnel an'
  Send-Ws ('{"t":"mm",' + (Rel $c[0] $c[1] $screen) + '}')
  Send-Ws '{"t":"ack"}'
  $frames = 0; $sw = [Diagnostics.Stopwatch]::StartNew(); $flip = $false
  while ($sw.ElapsedMilliseconds -lt 4000) {
    $flip = -not $flip
    Send-Ws ('{"t":"mm",' + (Rel ($c[0] + $(if ($flip) { 2 } else { 0 })) $c[1] $screen) + '}')
    $m = Receive-Ws 600
    if ($m -and $m.Type -eq 'Binary') { $frames++; Send-Ws '{"t":"ack"}' }
  }
  Check ($frames -ge 3) "Bilder fliessen über den Tunnel: $([Math]::Round($frames / ($sw.ElapsedMilliseconds / 1000), 1)) Bilder/s"
  Send-Ws ('{"t":"mm",' + (Rel $c[0] $c[1] $screen) + '}')

  "== Freigabe abschalten während der Sitzung"
  Toggle (ById $main 'InternetBox')
  $after = Next-Text 8000
  Check ($after -in '(Close)', '(Closed)', '{"t":"end","r":"host"}', '{"t":"end","r":"closed"}') "Verbindung der Person endet ($after)"
  Check (Wait-Until { (Tunnel-Processes).Count -eq 0 } 6000) 'cloudflared ist beendet'
  Check (Wait-Until { (Internet-Text $main) -like 'Aus.*' } 4000) 'Fenster zeigt die Freigabe wieder als aus'
  Check (Wait-Until { -not (Wait-Window $proc.Id 'Sitzung läuft' 300) } 8000) 'Sitzung ist beendet, Banner weg'
  Check ((Http-Status $link) -ne 200) "Internet-Link liefert die Seite nicht mehr (Status $(Http-Status $link))"
  $log = @($main.FindAll($Scope::Descendants, (Cond $AE::ControlTypeProperty ([System.Windows.Automation.ControlType]::ListItem))) | ForEach-Object { $_.Current.Name })
  $log | ForEach-Object { "  log     $($_ -replace '\((?:\d{1,3}\.){3}\d{1,3} über Internet\)', '(… über Internet)' -replace '\([0-9a-fA-F:]+ über Internet\)', '(… über Internet)' -replace 'von (?:\d{1,3}\.){3}\d{1,3} über', 'von … über')" }
  Check (@($log | Where-Object { $_ -like '*Internet-Freigabe aktiv:*' }).Count -eq 1) 'Protokoll: Internet-Freigabe aktiv'
  Check (@($log | Where-Object { $_ -like '*Internet-Freigabe beendet.*' }).Count -eq 1) 'Protokoll: Internet-Freigabe beendet'
  Check (@($log | Where-Object { $_ -like '*Zugriff erlaubt: Tunnel-Test (*über Internet) ist verbunden.*' }).Count -eq 1) 'Protokoll: verbunden über Internet'

  $main.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
  Check ($proc.WaitForExit(10000)) 'App beendet sich'
}
catch { $script:fails++; "  ABBRUCH $($_.Exception.Message) (Zeile $($_.InvocationInfo.ScriptLineNumber))" }
finally { if (-not $proc.HasExited) { $proc | Stop-Process -Force; "  info    Prozess zwangsweise beendet" } }

# ---------- Lauf 2: LokalDesk hart beenden, cloudflared muss mitgehen ----------
"== Absturz nachstellen: LokalDesk hart beenden"
$proc, $main = Start-App
try {
  Enable-Internet $proc.Id $main
  Check (Wait-Until { (Tunnel-Processes).Count -eq 1 } 15000) 'cloudflared läuft'
  Start-Sleep -Seconds 3
  $proc | Stop-Process -Force
  $proc.WaitForExit(5000) | Out-Null
  Check (Wait-Until { (Tunnel-Processes).Count -eq 0 } 6000) 'Windows beendet cloudflared zusammen mit LokalDesk'
}
catch { $script:fails++; "  ABBRUCH $($_.Exception.Message) (Zeile $($_.InvocationInfo.ScriptLineNumber))" }
finally {
  if (-not $proc.HasExited) { $proc | Stop-Process -Force }
  Tunnel-Processes | ForEach-Object { $_ | Stop-Process -Force; "  info    übrig gebliebenes cloudflared beendet" }
}
"== Ergebnis: $script:fails Fehler"
exit $script:fails
