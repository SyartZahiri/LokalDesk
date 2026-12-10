# Lädt cloudflared (das Tunnel-Programm von Cloudflare) von der offiziellen Stelle und legt es neben
# LokalDesk.exe. Nur nötig für die Internet-Freigabe; im lokalen Netzwerk braucht LokalDesk es nicht.
#
# Quelle: die offiziellen Releases von Cloudflare auf GitHub (github.com/cloudflare/cloudflared),
# dorthin verweist auch die Download-Seite von Cloudflare. Nach dem Laden wird geprüft, dass die
# Datei gültig von Cloudflare signiert ist. Sonst wird sie wieder gelöscht.
#
# Aufruf (PowerShell 7):   .\tools\get-cloudflared.ps1
param([string]$Folder = (Join-Path $PSScriptRoot '..\publish'))

$ErrorActionPreference = 'Stop'
$url = 'https://github.com/cloudflare/cloudflared/releases/latest/download/cloudflared-windows-amd64.exe'
New-Item -ItemType Directory -Force $Folder | Out-Null
$target = Join-Path (Resolve-Path $Folder) 'cloudflared.exe'
$temp = "$target.download"

"Lade $url"
Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $temp

$signature = Get-AuthenticodeSignature -FilePath $temp
$signer = $signature.SignerCertificate.Subject
if ($signature.Status -ne 'Valid' -or $signer -notmatch 'O="?Cloudflare, Inc\."?(,|$)') {
  Remove-Item $temp -Force
  throw "Die Datei ist nicht gültig von Cloudflare signiert (Status: $($signature.Status), Aussteller: $signer). Sie wurde gelöscht."
}

Move-Item $temp $target -Force
"Gespeichert: $target ({0:N1} MB)" -f ((Get-Item $target).Length / 1MB)
"Signatur:    $($signature.Status), $signer"
"Version:     $((& $target --version) -join ' ')"
