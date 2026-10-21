# Deployment: XKWorkstation (Pi) mit XKOrchestrator

## Reihenfolge

1. **Sicherung** (Daten und Release):
   ```powershell
   powershell -ExecutionPolicy Bypass -File D:\Backups\Pi\scripts\pull-stream-backup.ps1
   ssh xkiela@raspberrypi 'tar -C /opt -czf - --exclude=homedashboard/data homedashboard' > D:\Backups\Pi\homedashboard-release-<zeit>.tar.gz
   dotnet run --project D:\Repository\XKOrchestrator\tools\BackupVerify -- <archiv> <leeres-ziel>   # Restore-Probe, danach Ziel löschen
   ```
2. **Orchestrator auf Windows** installieren (`XKOrchestrator\ops\install.ps1`). Danach muss `/health` antworten, und der Tunnel meldet sich im Log mit „Tunnel zum Pi steht“.
3. **Token auf den Pi**: `machineToken` aus `%LOCALAPPDATA%\XKOrchestrator\secrets.json` nach `/opt/homedashboard/data/orchestrator.token` kopieren (Rechte 600).
4. **Workstation bauen** aus einem sauberen Checkout des committeten Stands, damit keine lokalen, nicht committeten Änderungen mitkommen:
   ```powershell
   git -C D:\Repository\XKWorkstation worktree add --detach <tmp> HEAD
   dotnet publish <tmp>\XKWorkstation.csproj -c Release -r linux-arm64 --self-contained -o <release>
   ```
5. **Auf den Pi**: Release nach `~/xkworkstation-staging` kopieren, aktuelle Version nach `/opt/homedashboard.prev-<zeit>` sichern (ohne `data/`). Dann:
   ```bash
   sudo systemctl stop xkworkstation
   rsync -a --delete --exclude data/ ~/xkworkstation-staging/ /opt/homedashboard/
   sudo systemctl start xkworkstation
   ```
6. **Prüfen**: `systemctl is-active xkworkstation`, `curl -s -o /dev/null -w '%{http_code}' http://127.0.0.1:5000/login` (200), `curl -s http://127.0.0.1:5090/health` (Tunnel), öffentliche URL, Anmeldung, Projects.

## Rollback

```bash
sudo systemctl stop xkworkstation
rsync -a --delete --exclude data/ /opt/homedashboard.prev-<zeit>/ /opt/homedashboard/
sudo systemctl start xkworkstation
```

- Die Datenbank bleibt unverändert, weil das Release kein neues Schema bringt. Die zusätzliche Rolle „Operator“ ist eine Datenzeile, die die alte Version ignoriert.
- Muss die Datenbank selbst zurück: Dienst stoppen, `data/workstation.db` aus der Sicherung einspielen und die WAL-Dateien entfernen.
- Ohne Token-Datei läuft die neue Version wie die alte, nur ohne Projects-Daten.
- Der Orchestrator lässt sich unabhängig davon zurückrollen (`XKOrchestrator\ops\rollback.ps1`).

## Verhalten bei Ausfällen

| Ausfall | Auswirkung |
|---|---|
| Orchestrator/Tunnel weg | Projects zeigt „veraltet“ bzw. „nicht erreichbar“. Manuelle Energieaktionen nur mit ausdrücklicher Bestätigung; Countdown und Tagesplan werden zurückgehalten (`Orchestrator:AutomaticPowerWhenUnreachable=false`). Alle übrigen Funktionen arbeiten normal. |
| Pi weg | Der Orchestrator koordiniert weiter (Leases und Hooks liegen auf Windows); nur die Weboberfläche fehlt. |
