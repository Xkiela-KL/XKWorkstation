# Hook-Probe (Phase 0)

Datum: 20.10.2026. Isolierter Wegwerfordner im Scratchpad mit einer projektlokalen `.claude/settings.json`. Jedes Hook-Ereignis ruft dort ein PowerShell-Logskript auf, das die stdin-JSON-Daten mitschreibt. Benutzerkonfiguration und Projekte blieben unverändert. Läufe mit `claude -p`, Modell Haiku, `--permission-mode default`; erlaubt waren nur `Bash(echo probe-main)`, `Bash(echo probe-sub)` und `Task`/`Agent`.

## Ergebnis

| Ereignis | CLI 2.1.246 (PATH, `claude rc`) | 2.1.299 (Desktop-Bundle) |
|---|---|---|
| SessionStart | ja (`source`) | ja (`source`, zusätzlich `scratchpad_dir`) |
| UserPromptSubmit | ja (`prompt_id`, `permission_mode`, `prompt`) | ja |
| PreToolUse | ja (`tool_name`, `tool_input`, `tool_use_id`) | ja, zusätzlich `effort` |
| PostToolUse | ja (`tool_response`, `duration_ms`) | ja |
| Stop | ja (`last_assistant_message`, `background_tasks`, `session_crons`) | ja |
| SessionEnd | ja (`reason`) | ja |
| **Prozess hart beendet** (`Stop-Process -Force`) | – | **nur SessionStart + UserPromptSubmit; kein Stop, kein SessionEnd** |

In allen Ereignissen gemeinsam: `session_id`, `transcript_path`, `cwd`, `hook_event_name`. Ab UserPromptSubmit zusätzlich `prompt_id`.

## Folgerungen

- **Befund:** Beide Versionen liefern die für die Beobachtung nötigen Felder. Ein Adapter kann `session_id` und `cwd` als Identität verwenden; daraus ergibt sich die Zuordnung zum Worktree.
- **Befund:** Ein Absturz oder Kill erzeugt kein Ende-Ereignis. Der Status „Stale“ muss sich daher aus einem Timeout seit dem letzten Ereignis ergeben (Vorschlag aus dem Review bestätigt).
- **Befund:** Zwischen Tool-Aufrufen gibt es keine Ereignisse. Ein lange denkender Agent wirkt also still. Ohne einen eigenen Heartbeat-Prozess bedeutet „Stale“ deshalb nur „seit X s nichts beobachtet“, nicht „tot“. Für die UI heißt das: Stale-Werte im Minuten-, nicht im Sekundenbereich, oder eine Prüfung, ob der Prozess noch lebt (PID aus dem Adapter).
- **Offen:** Subagent-Ereignisse (`SubagentStop`, Subagent-IDs). In beiden Läufen hat das Modell keinen Subagenten gestartet. Erneut mit einem stärkeren Modell oder einem expliziten Agent-Aufruf prüfen.
- **Offen:** Verhalten innerhalb einer echten Desktop-App-Session (UI statt `-p`), Worktree-Wechsel innerhalb einer Session, parallele Sessions im selben `cwd`.
- **Offen:** Ob PreToolUse-Hooks MCP-Tools (`mcp__monolith__*`) mit demselben Schema melden. Nötig für das Gateway-Konzept.
