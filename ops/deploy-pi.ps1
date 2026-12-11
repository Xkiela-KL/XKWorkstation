<#
.SYNOPSIS
  Deployt den committeten Stand von XKWorkstation auf den Pi (xkworkstation.service, /opt/homedashboard).
  Sicherung → Restore-Probe → Build aus sauberem Checkout → Token → Austausch → Prüfung. Rollback: -Rollback <prev-ordner>.
#>
param(
	[string]$Target = 'xkiela@raspberrypi',
	[string]$Rollback
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path "$PSScriptRoot\..").Path
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$backups = 'D:\Backups\Pi'
$ssh = @('-o', 'BatchMode=yes', '-o', 'StrictHostKeyChecking=yes')
function Step($m) { Write-Host "==> $m" -ForegroundColor Cyan }
function Remote([string]$cmd) { & ssh @ssh $Target $cmd; if ($LASTEXITCODE -ne 0) { throw "Remote-Befehl fehlgeschlagen: $cmd" } }

if ($Rollback) {
	Step "Rollback auf $Rollback"
	Remote "test -x '$Rollback/XKWorkstation' && sudo systemctl stop xkworkstation && rsync -a --delete --exclude data/ '$Rollback/' /opt/homedashboard/ && sudo systemctl start xkworkstation && systemctl is-active xkworkstation"
	return
}

Step 'Sicherung (Daten + Release)'
New-Item -ItemType Directory -Force $backups | Out-Null
& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'backup\pull-stream-backup.ps1')
if ($LASTEXITCODE -ne 0) { throw 'Datensicherung fehlgeschlagen' }
$dataBackup = Get-ChildItem $backups -Filter 'homedashboard-2*.tar.gz' | Sort-Object LastWriteTime | Select-Object -Last 1
cmd.exe /c "ssh -o BatchMode=yes -o StrictHostKeyChecking=yes $Target `"tar -C /opt -czf - --exclude=homedashboard/data homedashboard`" > `"$backups\homedashboard-release-$stamp.tar.gz`""
if ($LASTEXITCODE -ne 0) { throw 'Release-Sicherung fehlgeschlagen' }

Step 'Restore-Probe'
$probe = Join-Path $env:TEMP "xk-restore-$stamp"
dotnet run --project D:\Repository\XKOrchestrator\tools\BackupVerify -- $dataBackup.FullName $probe
$probeOk = $LASTEXITCODE -eq 0
Remove-Item $probe -Recurse -Force -ErrorAction SilentlyContinue
if (-not $probeOk) { throw 'Restore-Probe fehlgeschlagen – Deployment abgebrochen' }

Step 'Build aus sauberem Checkout (nur committete Änderungen)'
$commit = (git -C $repo rev-parse HEAD).Trim()
$wt = Join-Path $env:TEMP "xkws-$stamp"
git -C $repo worktree add --detach $wt $commit | Out-Null
$release = Join-Path $backups "release-$($commit.Substring(0,10))"
try {
	dotnet publish "$wt\XKWorkstation.csproj" -c Release -r linux-arm64 --self-contained -o $release --nologo -v q
	if ($LASTEXITCODE -ne 0) { throw 'Publish fehlgeschlagen' }
} finally {
	git -C $repo worktree remove --force $wt
}
$commit | Set-Content "$release\COMMIT" -Encoding ascii

Step 'Orchestrator-Token'
$secrets = Join-Path $env:USERPROFILE '.xkorchestrator\secrets.json'
if (Test-Path $secrets) {
	$token = (Get-Content $secrets -Raw | ConvertFrom-Json).machineToken
	$token | & ssh @ssh $Target 'umask 077; cat > /opt/homedashboard/data/orchestrator.token.new && mv /opt/homedashboard/data/orchestrator.token.new /opt/homedashboard/data/orchestrator.token'
	if ($LASTEXITCODE -ne 0) { throw 'Token konnte nicht übertragen werden' }
} else {
	Write-Warning 'XKOrchestrator ist auf dieser Maschine nicht installiert – Projects bleibt ohne Daten.'
}

Step 'Übertragen'
Remote "rm -rf ~/xkworkstation-staging && mkdir -p ~/xkworkstation-staging"
& scp -q -r @ssh "$release\*" "${Target}:xkworkstation-staging/"
if ($LASTEXITCODE -ne 0) { throw 'Übertragung fehlgeschlagen' }

Step 'Austausch (vorherige Version bleibt als /opt/homedashboard.prev-<zeit>)'
$prev = "/opt/homedashboard.prev-$stamp"
Remote "chmod +x ~/xkworkstation-staging/XKWorkstation && sudo rsync -a --exclude data/ /opt/homedashboard/ $prev/ && sudo chown -R xkiela:xkiela $prev && sudo systemctl stop xkworkstation && rsync -a --delete --exclude data/ ~/xkworkstation-staging/ /opt/homedashboard/ && sudo systemctl start xkworkstation"

Step 'To-do-CLI xktodo für Claude/Codex (/usr/local/bin/xktodo)'
Remote "sudo install -m 755 /opt/homedashboard/integrations/todo/xktodo /usr/local/bin/xktodo && sudo sed -i 's/\r$//' /usr/local/bin/xktodo && xktodo --help >/dev/null"

Step 'Prüfung'
Start-Sleep 8
Remote "systemctl is-active xkworkstation && curl -s -o /dev/null -w 'login %{http_code}\n' http://127.0.0.1:5000/login && (curl -s -m 5 http://127.0.0.1:5090/health || echo 'Tunnel noch nicht verbunden')"
$public = Invoke-WebRequest 'https://workplace.xkiela.dev/login' -UseBasicParsing -TimeoutSec 20
Write-Host "Öffentlich: $($public.StatusCode)"
Write-Host "Deployt: $commit. Rollback: ops\deploy-pi.ps1 -Rollback $prev" -ForegroundColor Green
