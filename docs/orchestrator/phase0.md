# Phase 0 – Nachweise, Capability-Matrix und Umsetzungsumfang

Stand: 20.10.2026. Grundlage: Architekturreview vom selben Tag. Alle Erhebungen nur lesend; einzige ausführende Probe: `ssh … hostname` vom Pi zur Workstation (strikte Hostschlüsselprüfung). Keine Änderung an Code, Diensten, Konfiguration, Worktrees oder Locks. Keine Secrets in diesem Dokument.

Kennzeichnung wie im Review: **Befund** (beobachtet), **Vorschlag** (nicht umgesetzt), **offen** (kein Nachweis).

---

## 1. Neue Befunde gegenüber dem Review

### 1.1 Korrekturen und geschlossene Lücken

| Thema | Review | Phase-0-Befund |
|---|---|---|
| Crontab-Auffälligkeit (Pi) | INI-artige Zeilen, unklar | Die Benutzer-crontab ist byte-identisch mit `/etc/idmapd.conf` (gleiche md5). Vermutlich versehentlich per `crontab <datei>` überschrieben. Enthält keine gültigen Jobs. |
| Backup | zwei `.tgz`, Inhalt ungeprüft | Beide Archive enthalten **kein `data/`** (keine `workstation.db`, keine JSON-Zustände) und **keine DataProtection-Keys** (liegen in `~/.aspnet/DataProtection-Keys`, 2 Keys). Es sind Binär-Snapshots vor einem Deploy. **Es existiert keine Datensicherung.** Kein Backup-Timer, kein Cronjob. |
| Pi→Windows-SSH | nicht End-to-End getestet | Funktioniert: `leonl@192.168.0.46` → `DESKTOP-23M7NCC`, rc=0. Alle drei Fingerprints in `known_hosts` auf dem Pi stimmen mit dem sshd der Workstation überein (per `ssh-keyscan localhost`). Kein `~/.ssh/config`, Ziel kommt aus `settings.json`. |
| Port 5000 / LAN | Firewall ungeprüft | INPUT-Policy ACCEPT, keine Regeln außer Tailscale. `0.0.0.0:5000` ist **im LAN per Klartext-HTTP erreichbar**. Zusätzlich Funnel `:8443` → `127.0.0.1:5000` (öffentlich). Also drei Eingänge: Cloudflare, Funnel, LAN. |
| sudo-Umfang (Pi) | ungeprüft | `xkiela` hat `(ALL) NOPASSWD: ALL`. Jede Codeausführung im App-Prozess ist damit Root auf dem Pi. |
| Datenrechte (Pi) | – | `data/*` ist `644`, Verzeichnisse `755`: jeder lokale Benutzer (u. a. `portfolio`) kann Identity-DB und Settings lesen. `/etc/xkworkstation.env` ist korrekt `600 root`. |
| Windows-Tailscale | nicht gefunden | Bestätigt: nicht installiert. Ein Tailnet zwischen beiden Hosts gibt es derzeit nicht. |
| Claude-Versionen | CLI 2.1.246 | CLI im PATH: **2.1.246**. Die Desktop-App (MSIX 2.42304.2.0) bringt eigene Claude-Code-Binaries mit: **2.1.295 und 2.1.299** unter `%APPDATA%\Claude\claude-code\`. `claude rc` über den Launcher nutzt die **CLI 2.1.246**. Es gibt also zwei Versionen mit möglicherweise unterschiedlichem Funktionsumfang. |
| Hooks/MCP global | ungeprüft | `~\.claude\settings.json`: nur `permissions.defaultMode=auto`, keine Hooks, keine MCP-Server. `~\.claude.json`: keine `mcpServers`. Desktop-Config: keine `mcpServers`. Phase 3 startet ohne bestehende Hooks, die zusammengeführt werden müssten. |
| Port 1985 | Funktion unbekannt | UE-Trace-Control-Port des Editors (Engine-Default), gebunden an **0.0.0.0**. `UnrealTraceServer.exe` läuft mit. Kein MCP, aber im LAN erreichbar. |
| unreal-mcp-Herkunft | offen | Engine-Plugin `C:\UE_5.8\Engine\Plugins\Experimental\ModelContextProtocol` (Epic, experimental). Start automatisch per `EditorPerProjectUserSettings.ini` (Port 8000, `bAutoStartServer=True`). |
| Git LFS | offen | git-lfs 3.6.1 installiert, Endpoint lokales Gitea. **0 LFS-Dateien**, keine Root-`.gitattributes`, kein `lockable`. `.uasset`/`.umap` sind normale Git-Blobs. Gitea-LFS-Locks stehen daher **nicht** als Asset-Sperre zur Verfügung. |
| Git-Remote | „Gitea-Ingress beweist nichts“ | `origin` = `http://localhost:3000/Xkiela/CoffeShopSimulator.git` (lokales Gitea auf der Workstation). Lokales `main` ist 13 Commits vor dem lokal bekannten `origin/main`. |
| Worktrees | 41, vier `locked initializing` | 41 Einträge (38 unter `BaristaLife-wt\`, 2 Codex). **3** gesperrt „initializing“: beide Codex-Worktrees (Ordner existieren **nicht mehr**) und `BaristaLife-wt\avoidance` (Ordner existiert). Nicht angefasst. |
| Zweiter Projektordner | Gleichheit offen | `C:\Users\leonl\Barista-Life\CoffeShopSimulator` ist Unterordner eines alten Klons mit gleichem Remote, HEAD 936 Commits hinter `main`, 10 660 Dateien als gelöscht gestaged. Veraltet, **nicht** verwenden. |
| Aktueller Claude-RC-Marker | „anderes Unreal-Projekt“ | Der Marker zeigt auf `C:\Repository\Unreal Engine\ZombieGame`. Die Task-Beschreibung nennt einen anderen, veralteten Markerpfad. |

### 1.2 Bereits vorhandene Koordination in Barista Life (wichtig für die Architektur)

**Befund:** Das Projekt hat schon ein **freiwilliges Dateilock-Protokoll**: `.claude\locks\PROTOCOL.md` und `lock.ps1`. Locks: `editor`, `headless`, `main-branch`, `asset:<Name>`. Atomar über `CreateNew`. `editor` und fremde `asset:`-Locks schließen sich gegenseitig aus. FIFO-`test-queue.txt` hinter dem Mutex `Local\BaristaLifeTestQueue`. Aktuell kein Lock gehalten, Queue leer.

Der Orchestrator soll dieses Protokoll ablösen, aber nicht einfach daneben stellen. Zwei parallele Sperrsysteme sind schlechter als eines. **Vorschlag:** In der Übergangszeit liest der Windows-Dienst die bestehenden Lockdateien als externe Belegung und vergibt nichts, was ihnen widerspricht. Danach wird `lock.ps1` zu einem Client des Dienstes umgebaut.

**Befund:** Gleichzeitig laufen **5 `monolith_proxy.exe`**, je einer pro Claude-Session, alle gegen **einen** Editor (PID 43068). Dazu kommen aktive **Codex**-Prozesse (`codex`, `codex-windows-sandbox-service`) und ein `CodexClaudePingPong`-Bridge-Skript, das selbst Claude-Sessions startet. Das ist eine zweite Agentenfamilie, die der Orchestrator ebenfalls erfassen muss.

### 1.3 Konkurrierende Build-/Editor-Steuerung

**Befund:** `.claude\skills\ue-build-start\scripts\build-start.ps1` (in Git versioniert) ist bereits ein Build-Controller:
- Modus `Editor` beendet **alle** `UnrealEditor*`-Prozesse: erst `CloseMainWindow`, nach 20 s **`Stop-Process -Force`**. Das trifft auch `-Cmd`-Läufe aus anderen Worktrees. Ungespeicherte Änderungen gehen dabei ohne Rückfrage verloren.
- Danach `Build.bat … -WaitMutex` und Neustart des Editors mit `-LiveCoding=false`.
- Weitere Modi: `EditorBuild`, `Game`, `Cook`, `Package` (RunUAT), `Automation` (UnrealEditor-Cmd).
- `SKILL.md` ist veraltet (nennt ZombieGame und einen falschen Pfad).

Live Coding ist deaktiviert: Settings `bEnabled=False`, Editorstart mit `-LiveCoding=false`. **Aber** unreal-mcp (`LiveCodingToolset.CompileLiveCoding`) und Monolith (`editor.trigger_build`/`editor.live_compile`) können es per Tool auslösen. Laut `PROTOCOL.md` blockiert eine aktive Live-Coding-Session UBT für alle Ordner.

---

## 2. Vollständige Liste der mutierenden Pfade

### 2.1 Workstation (Pi)

| # | Pfad | Auslöser | Rechteprüfung im Code | Bestätigung | Ergebnisbewertung |
|---|---|---|---|---|---|
| 1 | Wake-on-LAN | `Home.razor` → `PowerControlService` → `WakeOnLanService` | nur angemeldet | nein | immer „Erfolg“ |
| 2 | Sleep | `Home.razor` → `PowerControlService.cs:53` | nur angemeldet | **nein** | `exit 0` ∨ stderr enthält „closed“ ∨ Timeout −2 → Erfolg (`:65-67`) |
| 3 | Hibernate `shutdown /h` | `:54` | nur angemeldet | **nein** | wie 2 |
| 4 | Restart `shutdown /r /f /t 0` | `:55` | nur angemeldet | ja | wie 2 |
| 5 | Shutdown `shutdown /s /f /t 0` | `:56` | nur angemeldet | ja | wie 2 |
| 6 | Sperren/Trennen | `:57` | nur angemeldet | nein | exit 0 |
| 7 | Info-Abfrage per SSH | Button + automatisch 20 s nach Online (`StatusMonitorService.cs:159-164`) | angemeldet / Hintergrund | – | exit 0 |
| 8 | Sleep-Timer (Sleep/Hibernate/**Shutdown**) | `SleepTimerService.cs:66-82` | Start: `RequireAdminAsync`; **Abbrechen: nur `AuthorizeView`**; Auslösung: keine | keine beim Auslösen | Ergebnis verworfen, kein Online-Check; globaler Singleton, ein Admin überschreibt still den Timer eines anderen |
| 9 | Täglicher Energiesparplan | `StatusMonitorService.cs:203-223` | Konfiguration: Admin; Auslösung: Hintergrund | keine | `LastAutoSleepDate` wird **vor** der Ausführung persistiert, ein Fehlschlag wird also nie wiederholt; Ergebnis verworfen |
| 10 | Claude RC | `Home.razor:485` → `ClaudeRcService.cs:20-46` | **keine Prüfung im Code**, nur `AuthorizeView` | nein | Exit-Code von `schtasks` zählt; ein fehlgeschlagenes `Set-Content` meldet trotzdem Erfolg mit **altem Marker** |
| 11 | Pi-Shutdown `sudo shutdown -h now` | `HostPowerService.cs` | `RequireAdminAsync` | ja | **kein Timeout**, stdout nie gelesen |
| 12 | Pi-Restart | `HostPowerService.RestartAsync` | – | – | toter Code |
| 13 | SSH-Test `echo XK_OK` | `Settings.razor` | Seite Admin | – | speichert vorher, testet auch bei ungültigen Werten |
| 14 | `settings.json` schreiben | `SettingsService.cs:44-55` | Seite Admin / `RequireAdminAsync` | – | nicht atomar; eine defekte Datei wird still durch Defaults ersetzt; Lost Update zwischen Settings-Seite und Home |
| 15 | `actionlog.json` schreiben | `ActionLogService.Add` | intern | – | nicht atomar |
| 16 | **Protokoll leeren** | `Home.razor:245` → `:509` | **keine** (außerhalb `AuthorizeView`) | **nein** | – |
| 17 | `monitor.json` | `StatusMonitorService` | Hintergrund | – | nicht atomar |
| 18 | Ping | `StatusMonitorService` | Hintergrund | – | – |
| 19 | `portfolio-lastseen.json` | `Admin/Portfolio.razor` | Seite Admin | – | – |
| 20 | DB-Migration + Admin-Seed | `Program.cs:101-105` | Start | – | ohne Backup, ohne Schutz |
| 21 | Benutzerverwaltung | `Admin/Users.razor` → `UserAdminService` | Seite Admin; Schutz für den letzten Admin vorhanden | nur beim Löschen | – |
| 22 | Eigenes Passwort / Login | `Account.razor`, `Login.razor` | selbst / anonym | – | – |

Rollen: nur `Administrator` und `User` (`Persistence/IdentitySeeder.cs:6`). Keine Policies, keine Prüfungen auf Service-Ebene.

### 2.2 Workstation (Windows-PC)

| Pfad | Befund |
|---|---|
| Task `ClaudeRC` | Kein Trigger, nur `schtasks /run`. Interactive, Limited, **MultipleInstances=IgnoreNew**. Weil der Launcher `start` nutzt, endet der Task sofort; IgnoreNew verhindert also **keine** zweite `claude rc`-Instanz. ExecutionTimeLimit 72 h. Letzter Lauf 21.09.2026. |
| `claude-rc-launch.bat` | `set /p TARGET=<marker`, Existenzprüfung, `start "…" cmd /k "cd /d "%TARGET%" && claude rc"`. Durch die verschachtelten Anführungszeichen wird ein `&` im Pfad hier ein zweites Mal als Befehl gelesen. |
| Andere geplante Tasks | Keine Task-Aktion führt shutdown/powrprof/Stop-Computer/Restart-Computer aus. |
| Energiesparzustände | S3, Ruhezustand, Hybrid, Schnellstart. Power-Plan-Timeouts und Windows-Update-Neustarts: **offen**. |

### 2.3 Barista Life / Unreal

| Zugang | Mutierende Fähigkeiten (Auswahl) | Eigene Sperre |
|---|---|---|
| unreal-mcp `127.0.0.1:8000` (Engine-Plugin) | `CompileLiveCoding`, Start/Stop von PIE, Plugin erstellen/aktivieren, Config-Sections setzen, Assets öffnen/auswählen; GameplayTestToolset: Actors spawnen, Assets erzeugen und speichern; StateTreeAuthoring: `compile_and_save` | keine; ob parallele Requests serialisiert werden, ist **offen** |
| Monolith `127.0.0.1:9316` über 5 Proxys | Saves (`save_dirty_assets`, `save_packages`, direktes `SavePackage`), `editor.run_python`, `editor.run_console_command`, `editor.load_level` (verwirft ungespeicherte Änderungen), `delete_assets` (mit `force`), rename/reparent, Import, `batch_execute`, `trigger_build`/`live_compile`, **`monolith.update install` (lädt Code von GitHub)** | Registry-Lock nur während des Lookups, nicht während der Ausführung |
| `build-start.ps1` | Editor beenden (Force), Build, Editor-Neustart, Cook/Package, Automation | `-WaitMutex` nur für UBT |
| `.claude\locks\lock.ps1` | freiwillige Locks | ja, kooperativ |
| `CodexClaudePingPong` | startet Claude-Sessions | – |
| UE-Trace `0.0.0.0:1985` | Trace-Steuerung | – |
| Manuell im Editor / Shell | alles | – |

**Folgerung:** `editor.run_python` und `run_console_command` machen jede Klassifikation nach Lesen/Schreiben auf Monolith-Ebene wertlos. Wer diese Aktionen nutzen darf, kann alles. Das Gateway muss sie entweder sperren oder wie exklusive Editor-Mutationen behandeln.

---

## 3. Bedrohungsmodell (Kurzfassung)

Angreifer und Fehlerquellen, nach Priorität:

1. **Internet über Funnel `:8443` und Cloudflare.** Anonymer Zugriff nur auf Login und statische Assets. Risiken: Credential Stuffing (Lockout vorhanden), offener Redirect nach dem Login (R14). Vom Funnel aus greift kein Cloudflare Access.
2. **Angemeldeter Benutzer mit Rolle `User`.** Kann den PC schlafen legen, in den Ruhezustand schicken, neu starten, herunterfahren und sperren, und danach **das Protokoll leeren** (R4, R5).
3. **Kompromittiertes oder bösgläubiges Admin-Konto.** Gelangt über `SshUser` mit führendem `-o…` zu lokaler Codeausführung auf dem Pi (R2), wegen `NOPASSWD: ALL` als Root. Über den Claude-Projektpfad zu Codeausführung auf dem PC (R1). Über einen frei setzbaren `Host` plus `accept-new` lässt sich der SSH-Schlüssel des Pi gegen einen beliebigen Host richten (R13).
4. **LAN-Teilnehmer.** Klartext-HTTP auf `:5000`, das Cookie ist dort nicht `Secure` (R15). `rpcbind :111` und UE-Trace `:1985` sind offen. sshd auf dem PC erlaubt Passwort-Login und hat eine Firewallregel für das Profil *Public* und jede Remote-Adresse.
5. **Andere lokale Benutzer auf dem Pi.** Lesen `data/workstation.db` (Passwort-Hashes).
6. **Agenten untereinander (nicht bösartig).** Fünf Claude-Sessions plus Codex, ein Editor, kein erzwungener Lock. `build-start.ps1` killt den Editor anderer Sessions. Dirty `.umap`/`.uasset` liegen in `main`. Typische Fehler: Datenverlust durch Force-Kill, `load_level` oder einen konkurrierenden Save, und konkurrierende Live-Coding-Aufrufe.
7. **Betriebsrisiken.** Keine Datensicherung bei SD-Karten-Speicher; nicht atomare JSON-Writes; automatische Migration beim Start.

Vertrauensgrenzen: Browser ↔ Pi (Identity/RBAC), Pi ↔ Windows (heute: ein SSH-Schlüssel mit **Admin**-Rechten auf Windows, denn `leonl` ist in der Gruppe Administratoren), Agent ↔ Editor (heute keine).

---

## 4. Capability-Matrix (Ist-Zustand)

| Fähigkeit | Claude Desktop (2.1.29x) | Claude CLI / `claude rc` (2.1.246) | Codex | Manuell |
|---|---|---|---|---|
| Registriert | manuell möglich | manuell möglich | manuell möglich | – |
| Beobachtet (Hooks) | **nachgewiesen** für das Bundle 2.1.299 im `-p`-Modus (siehe `hook-probe.md`); im Desktop-UI offen | **nachgewiesen** (2.1.246, `-p`) | offen (eigener Mechanismus) | nein |
| Koordiniert | nur kooperativ (`lock.ps1`) | nur kooperativ | nur kooperativ | nein |
| Steuerbar (Start) | nein | Start über `ClaudeRC`, ohne Session-ID und ohne Ergebnisrückmeldung | über PingPong-Bridge, ungeprüft | – |
| Autonom fortsetzbar | nein (kein Nachweis) | nein | nein | – |

Das MVP bleibt auf **Registriert und Beobachtet** beschränkt.

---

## 5. Entscheidungsvorschläge

| Frage | Vorschlag | Begründung |
|---|---|---|
| Transport Pi ↔ Windows | **Vom Windows-Dienst aufgebauter SSH-Reverse-Tunnel** (`ssh -R`) zu einem nur an Loopback gebundenen Maschinen-Endpunkt auf dem Pi; eigener, per `authorized_keys` eingeschränkter Schlüssel (`restrict,port-forwarding,permitlisten=…`); Host-Pinning; zusätzlich ein Token oder mTLS auf Anwendungsebene | Tailscale fehlt unter Windows; SSH ist nachweislich funktionsfähig; es entsteht kein neuer eingehender Port auf Windows |
| Bestehender Pi→Windows-SSH | Langfristig auf einen **nicht administrativen** Windows-Benutzer mit eingeschränktem Befehl umstellen oder durch den Dienst ersetzen | Heute ist es ein Admin-Schlüssel mit beliebiger Befehlsausführung |
| Dienstidentität Windows | eigenes virtuelles Dienstkonto (`NT SERVICE\XKOrchestrator`), nicht LocalSystem; Helfer in der Benutzersitzung als `leonl` | wie im Review vorgeschlagen |
| Repository | `D:\Repository\XKOrchestrator`, neues Gitea-Repo | **vom Nutzer zu bestätigen** |
| Lock-Autorität | Windows-Dienst; vorhandenes `lock.ps1` wird zum Client | eine Autorität statt zwei |
| Asset-Sperren | interne branchübergreifende Reservierungen des Dienstes | LFS-Locks sind nicht verfügbar (0 LFS-Dateien) |
| Live Coding | in beiden MCP-Zugängen sperren; C++ nur über den Build-Worker | konkurrierender Build-Pfad |
| `editor.run_python` / `run_console_command` / `monolith.update` | im Gateway standardmäßig gesperrt | umgehen jede Klassifikation; `monolith.update` lädt fremden Code |

### Backup und Restore (konkret)

1. **Pi, täglich** (systemd-Timer, nicht crontab): `sqlite3 workstation.db ".backup '<ziel>/workstation-<datum>.db'"` (WAL-konsistent), dazu `settings.json`, `monitor.json`, `actionlog.json`, `~/.aspnet/DataProtection-Keys/`, `/etc/xkworkstation.env` (root, separat und verschlüsselt) und das Release-Manifest (SHA-256 aller Dateien unter `/opt/homedashboard`).
2. **Externes Ziel:** Vorschlag `D:\Backups\Pi\homedashboard\` auf der Workstation (per `rsync`/`scp` vom Pi, wenn der PC online ist) oder ein USB-Datenträger am Pi. Aufbewahrung 14 tägliche und 8 wöchentliche Stände. **Ziel muss der Nutzer bestätigen.**
3. **Restore-Nachweis:** Backup in einen Wegwerfordner auf Windows entpacken, App lokal mit `ASPNETCORE_ENVIRONMENT=Development` und Content-Root auf diese Kopie starten, Login und Settings prüfen. **Nie** gegen die Live-DB.
4. **Vor jedem Deploy mit Migration:** gezieltes Backup plus Prüfung, ob `Program.cs:103` eine Migration anwenden wird (`dotnet ef migrations list` gegen die Kopie).

### Hook-Kompatibilitätsprobe (Protokoll, noch nicht ausgeführt)

Die Probe braucht eine Konfigurationsänderung und daher eine eigene Freigabe.
1. Wegwerf-Repo `D:\Scratch\hookprobe` mit `.claude\settings.json`, die für SessionStart, PreToolUse, PostToolUse, Stop, SessionEnd, SubagentStart/Stop einen Logger aufruft (`powershell -File log.ps1`; hängt stdin als JSONL an).
2. Eine Session je Kanal: Desktop-App (2.1.299), CLI 2.1.246 und `claude rc`. Dabei eine Subagent-Nutzung und ein Worktree-Wechsel; die Session wird einmal abgebrochen (kill statt sauberem Ende).
3. Auswertung: Welche Felder (`session_id`, `cwd`, `transcript_path`, Subagent-IDs) kommen in welchem Kanal an? Fehlt SessionEnd beim Kill? Ist die Zuordnung bei parallelen Worktrees eindeutig?
4. Ergebnis landet als `docs/orchestrator/hook-probe.md`. Projekte und Benutzerkonfiguration bleiben unberührt.

---

## 6. Umsetzungsumfang

### Phase 0.5 – Sicherheitshärtung (vor jeder Orchestrator-Arbeit, klein, eigenständig)

Bestehender Code, keine neue Architektur:

| ID | Änderung | Dateien |
|---|---|---|
| R2 | `SshUser`/`Host` per Allowlist-Regex validieren (beim Speichern **und** in `RemoteCommandService`), `--` vor dem Ziel einfügen | `RemoteCommandService.cs`, `Settings.razor` |
| R1 | Claude-Projektpfad validieren (absoluter Windows-Pfad, Zeichen-Allowlist ohne `" & | < > ^ % !` und typografische Anführungszeichen); Pfad nicht in den Befehlsstring einsetzen, sondern Base64-kodiert übergeben und erst in PowerShell dekodieren; Marker als UTF-8 ohne BOM schreiben | `ClaudeRcService.cs`, `Settings.razor`; Launcher auf `cd /d "%TARGET%"` ohne äußeres Quoting umstellen |
| R3 | `RequireAdminAsync` in `OnClaudeRcClicked` und beim Abbrechen des Timers | `Home.razor` |
| R4 | „Protokoll leeren“ nur für Admins, mit Bestätigung, und das Leeren selbst ins Protokoll schreiben | `Home.razor`, `ActionLogService.cs` |
| R14 | `ReturnUrl` nur als lokale URL akzeptieren (`Url.IsLocalUrl` bzw. `Uri`-Prüfung) | `IdentityRedirectManager.cs` |
| R11 | `UpdateSecurityStampAsync` nach Rollenänderung | `UserAdminService.cs` |
| R6/R7 | „closed“ und Timeout als **Ergebnis unbekannt** werten, nicht als Erfolg; Set-Content mit `-ErrorAction Stop` | `PowerControlService.cs`, `ClaudeRcService.cs` |
| R10 | Timeout und stdout-Drain in `HostPowerService` | `HostPowerService.cs` |

Betrieb (nur mit Freigabe, außerhalb des Repos): Backup-Timer einrichten; die defekte crontab entfernen (`crontab -r` nach Sichtung); `chmod 750 /opt/homedashboard/data`; entscheiden, ob Funnel `:8443` und LAN-`:5000` nötig sind (Vorschlag: Kestrel an `127.0.0.1:5000` binden und Funnel abschalten, wenn Cloudflare reicht); `sudo` für xkiela auf `systemctl poweroff/reboot` beschränken; sshd auf dem PC: `PasswordAuthentication no` und die Regel `sshd` auf Profil *Private* bzw. die Pi-IP begrenzen.

**Abnahme:** Unit-Tests für die Validatoren (böswillige Pfade und SshUser-Werte werden abgewiesen); ein `User`-Konto kann das Protokoll nicht leeren und Claude RC nicht starten; Login mit `ReturnUrl=https://example.com` leitet auf `/` um.
**Rollback:** einzelner Revert-Commit; kein Schema- oder Datenformatwechsel.

### Phase 1 – lesende Projects-Ansicht

Unverändert wie im Review. Ergänzend: Der Projektkatalog übernimmt die bestehenden `ClaudeProjects`-Einträge per Migration, und Barista Life wird mit dem kanonischen Root `X:\Repository\UnrealEngine\BaristaLife` angelegt. Ohne Windows-Dienst zeigt Phase 1 nur Katalogdaten und PC-Status; der Agentenstatus steht auf „nicht beobachtet“.

### Phasen 2–5

Inhaltlich wie im Review, mit diesen Ergänzungen:
- **Phase 2:** Die Lease-Engine importiert die Belegungen aus `.claude\locks\` als externe Holds (nur lesend).
- **Phase 3:** Codex-Sessions und die PingPong-Bridge als eigene Provider erfassen. Im Gateway standardmäßig sperren: `run_python`, `run_console_command`, `live_compile`/`trigger_build`/`CompileLiveCoding`, `load_level`, `delete_assets force`, `monolith.update`. Die 5 Proxys pro Session werden auf das Gateway umgestellt: `MONOLITH_URL` zeigt auf das Gateway und `.mcp.json` auf eine Gateway-URL statt direkt auf `:8000`.
- **Phase 4:** `build-start.ps1` wird ein Client des Build-Workers, das Force-Kill entfällt. **Speicherbudget:** Auf X: sind nur **42,9 GB** frei. Isolierte Snapshot-Workspaces mit eigenem `Intermediate`/`Binaries` brauchen pro Snapshot erfahrungsgemäß zweistellige GB. Vorschlag: ein einziger wiederverwendeter Build-Workspace (inkrementell, per `git checkout --force <commit>` + `git clean` bei Ruhe) statt eines Snapshots pro Build, Snapshots nur als Manifest; oder ein anderer Datenträger (C: hat 117 GB frei). **Vorher entscheiden.**

---

## 7. Offene Punkte nach Phase 0

1. Hook-Probe: ausgeführt, Ergebnis in `hook-probe.md`. Offen sind noch Subagent-Ereignisse, das Desktop-UI und MCP-Tools in PreToolUse.
1a. Datensicherung: Skripte liegen unter `ops/backup/`. Die Installation auf dem Pi und den Scheduled Task auf dem PC führt der Nutzer aus (für mich gesperrt: Schreiben über SSH auf dem Pi). Danach einmal den Restore prüfen: Archiv entpacken und `integrity_check` sowie die Benutzeranzahl in der Kopie kontrollieren. **Nicht** die App gegen die Kopie starten: `StatusMonitorService` würde dabei SSH-Abfragen und gegebenenfalls den Energiesparplan gegen den echten PC auslösen.
2. Ob unreal-mcp parallele Requests serialisiert (Code-Analyse von `ModelContextProtocolServer.cpp` oder eine kontrollierte Probe).
3. Wer den Editor gestartet hat (der Elternprozess existiert nicht mehr) und wer die Codex-Worktrees angelegt hat bzw. ob sie verwaist sind; `avoidance` ist weiterhin gesperrt.
4. Inhalt von `administrators_authorized_keys` (nur mit Admin-Rechten lesbar; 101 Byte ≈ ein Schlüssel).
5. Deploy-Verfahren (auf dem Pi kein Skript; vermutlich wird von Windows kopiert).
6. Power-Plan-Timeouts und Windows-Update-Neustarts auf dem PC.
7. Nutzerentscheidungen: Rollenmatrix (soll `User` weiter Power-Aktionen haben?), Funnel/LAN, Backup-Ziel, Repo-Ort, Speicher für Build-Snapshots.
