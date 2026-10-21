# Holt die Pi-Sicherungen auf die Workstation (Kopie außerhalb der SD-Karte).
# Läuft als Scheduled Task "XKWorkstation Backup Pull" (täglich und bei Anmeldung).
# Die Archive sind klein (KB-Bereich); hier wird nichts gelöscht.
$ErrorActionPreference = 'Stop'
$dest = 'D:\Backups\Pi\homedashboard'
$log = Join-Path $dest 'pull.log'
New-Item -ItemType Directory -Force $dest | Out-Null

function Write-Log($msg) { "$(Get-Date -Format s) $msg" | Out-File -Append -Encoding utf8 $log }

try {
	& scp.exe -q -o BatchMode=yes -o StrictHostKeyChecking=yes -o ConnectTimeout=10 `
		'xkiela@raspberrypi:backups/homedashboard/homedashboard-*.tar.gz' "$dest\"
	if ($LASTEXITCODE -ne 0) { throw "scp Exit-Code $LASTEXITCODE" }
	$newest = Get-ChildItem $dest -Filter 'homedashboard-*.tar.gz' | Sort-Object Name | Select-Object -Last 1
	Write-Log "OK, neuestes Archiv: $($newest.Name)"
} catch {
	Write-Log "FEHLER: $_"
	exit 1
}
