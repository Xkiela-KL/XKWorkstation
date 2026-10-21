# Tägliche Datensicherung der Workstation-App vom Pi auf die Workstation (außerhalb der SD-Karte).
# Führt stream-backup.py per SSH aus: Die Sicherung entsteht im Speicher des Pi und wird gestreamt; auf dem Pi
# wird nichts geschrieben. Jede Sicherung wird mit einem Integritätstest der Datenbank erzeugt. Gelöscht wird hier nichts.
param(
	[string]$Destination = 'D:\Backups\Pi',
	[string]$Target = 'xkiela@raspberrypi'
)
$ErrorActionPreference = 'Stop'
$script = Join-Path $PSScriptRoot 'stream-backup.py'
$log = Join-Path $Destination 'stream-backup.log'
New-Item -ItemType Directory -Force $Destination | Out-Null
$file = Join-Path $Destination ("homedashboard-{0}.tar.gz" -f (Get-Date -Format 'yyyyMMdd-HHmmss'))
$part = "$file.part"

function Write-Log($m) { "$(Get-Date -Format s) $m" | Out-File -Append -Encoding utf8 $log }

try {
	# cmd für binärsichere Umleitung (Windows PowerShell 5.1 würde den Datenstrom als Text verändern).
	cmd.exe /c "ssh -o BatchMode=yes -o StrictHostKeyChecking=yes -o ConnectTimeout=15 $Target python3 - < `"$script`" > `"$part`""
	if ($LASTEXITCODE -ne 0) { throw "ssh/python Exit-Code $LASTEXITCODE" }
	if ((Get-Item $part).Length -lt 1024) { throw 'Sicherung unplausibel klein' }
	Move-Item $part $file
	Write-Log "OK $([IO.Path]::GetFileName($file)) $((Get-Item $file).Length) Bytes"
} catch {
	Remove-Item $part -ErrorAction SilentlyContinue
	Write-Log "FEHLER: $_"
	exit 1
}
