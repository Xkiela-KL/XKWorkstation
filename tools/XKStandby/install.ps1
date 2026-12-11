<#
.SYNOPSIS
  Installiert oder aktualisiert XKStandby (eigener Standby-Mechanismus) auf der Workstation.

.DESCRIPTION
  1. Veröffentlicht den Agent nach %USERPROFILE%\.xkstandby\app (vorherige Version -> app.previous).
  2. Registriert die geplante Aufgabe "XKStandby" (bei Anmeldung, in der Benutzersitzung, Neustart bei Absturz).
  3. Einmalig mit Adminrechten (UAC-Abfrage): Ordner C:\ProgramData\XKStandby und die Aufgabe
     "XKStandby PowerRequests", die als SYSTEM jede Minute "powercfg /requests" nach requests.txt schreibt.
     Mit -SkipSystemTask wird dieser Schritt übersprungen (z. B. bei reinen Updates).
  Energieeinstellungen von Windows werden nicht verändert. Ausgelöst wird erst, wenn die Automatik auf der
  Website eingeschaltet ist (Standard: aus, Testmodus an).

  Entfernen: tools\XKStandby\install.ps1 -Uninstall
#>
param(
	[switch]$SkipSystemTask,
	[switch]$Uninstall,
	[switch]$SystemPart
)
$ErrorActionPreference = 'Stop'
$data = Join-Path $env:ProgramData 'XKStandby'
$systemTask = 'XKStandby PowerRequests'
$agentTask = 'XKStandby'

if ($SystemPart) {
	# Läuft erhöht (aus dem Hauptskript per UAC gestartet).
	New-Item -ItemType Directory -Force $data | Out-Null
	# Benutzer dürfen hier schreiben (Agent, Website per SSH); die Hilfsaufgabe schreibt als SYSTEM.
	& icacls $data /grant '*S-1-5-32-545:(OI)(CI)M' | Out-Null
	$cmd = "powercfg /requests > `"$data\requests.tmp`" 2>&1 && move /y `"$data\requests.tmp`" `"$data\requests.txt`" >nul"
	$action = New-ScheduledTaskAction -Execute 'cmd.exe' -Argument "/c $cmd"
	$repeat = New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(1) -RepetitionInterval (New-TimeSpan -Minutes 1)
	$boot = New-ScheduledTaskTrigger -AtStartup
	$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Minutes 1) -MultipleInstances IgnoreNew
	$principal = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
	Register-ScheduledTask -TaskName $systemTask -Action $action -Trigger @($repeat, $boot) -Settings $settings -Principal $principal -Force | Out-Null
	Start-ScheduledTask -TaskName $systemTask
	return
}

function Step($m) { Write-Host "==> $m" -ForegroundColor Cyan }
$root = Join-Path $env:USERPROFILE '.xkstandby'
$app = Join-Path $root 'app'

if ($Uninstall) {
	Step 'Aufgaben entfernen'
	if (Get-ScheduledTask -TaskName $agentTask -ErrorAction SilentlyContinue) { Stop-ScheduledTask $agentTask; Unregister-ScheduledTask $agentTask -Confirm:$false }
	Get-Process XKStandby -ErrorAction SilentlyContinue | Stop-Process -Force
	if (Get-ScheduledTask -TaskName $systemTask -ErrorAction SilentlyContinue) {
		Start-Process powershell -Verb RunAs -Wait -ArgumentList "-NoProfile -Command Unregister-ScheduledTask -TaskName '$systemTask' -Confirm:`$false"
	}
	return
}

Step 'Veröffentlichen'
$staging = Join-Path $root "staging-$(Get-Date -Format 'yyyyMMdd-HHmmss')"
dotnet publish (Join-Path $PSScriptRoot 'XKStandby.csproj') -c Release -r win-x64 --self-contained -o $staging --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'Publish fehlgeschlagen' }
(git -C $PSScriptRoot rev-parse HEAD) | Set-Content (Join-Path $staging 'COMMIT') -Encoding ascii

Step 'Laufende Instanz stoppen'
if (Get-ScheduledTask -TaskName $agentTask -ErrorAction SilentlyContinue) { Stop-ScheduledTask -TaskName $agentTask }
Get-Process XKStandby -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 1

Step 'Version austauschen'
$previous = Join-Path $root 'app.previous'
if (Test-Path $previous) { Remove-Item $previous -Recurse -Force }
if (Test-Path $app) { Move-Item $app $previous }
Move-Item $staging $app

Step 'Geplante Aufgabe "XKStandby" (bei Anmeldung)'
$user = "$env:USERDOMAIN\$env:USERNAME"
$action = New-ScheduledTaskAction -Execute (Join-Path $app 'XKStandby.exe') -WorkingDirectory $app
$trigger = New-ScheduledTaskTrigger -AtLogOn -User $user
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit ([TimeSpan]::Zero) `
	-RestartCount 99 -RestartInterval (New-TimeSpan -Minutes 1) -MultipleInstances IgnoreNew
$principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Limited
Register-ScheduledTask -TaskName $agentTask -Action $action -Trigger $trigger -Settings $settings -Principal $principal -Force | Out-Null

if (-not $SkipSystemTask) {
	Step 'Hilfsaufgabe für Energieanforderungen (Adminrechte, UAC-Abfrage)'
	$p = Start-Process powershell -Verb RunAs -Wait -PassThru -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -SystemPart"
	if ($p.ExitCode -ne 0) { throw "Hilfsaufgabe konnte nicht eingerichtet werden (Exit-Code $($p.ExitCode))" }
}

Step 'Starten'
Start-ScheduledTask -TaskName $agentTask
$status = Join-Path $data 'status.json'
$started = Get-Date
do {
	Start-Sleep -Seconds 3
	$ok = (Test-Path $status) -and (Get-Item $status).LastWriteTime -gt $started
} until ($ok -or ((Get-Date) - $started).TotalSeconds -gt 45)
if (-not $ok) { throw 'XKStandby schreibt keinen Status' }
Write-Host 'XKStandby läuft.' -ForegroundColor Green
