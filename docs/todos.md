# To-do-Listen pro Projekt

Auf **Projects → (Projekt) → To-dos** lassen sich beliebig viele Listen pro registriertem Projekt anlegen,
umbenennen und löschen sowie Einträge hinzufügen, bearbeiten, abhaken und entfernen (Rolle Operator oder Administrator;
Viewer lesen nur). Die Projektkarte auf `/projects` zeigt die offenen Einträge, der Tab „To-dos“ ihre Anzahl.

## Ablage

Jede Liste ist eine Markdown-Datei auf dem Pi:

```
/opt/homedashboard/data/todos/<projekt-id>/<liste>.md
```

```markdown
# Bugs

- [ ] Kollision am Tor prüfen
- [x] Licht im Hangar
```

Andere Zeilen (Notizen) bleiben beim Bearbeiten erhalten. Gelöschte Listen landen in `data/todos/.deleted/`.
`data/todos/projects.json` schreibt die Website aus dem Orchestrator-Stand (ID, Name, Windows-Repo-Pfad), damit das CLI
Projekte auch kennt, wenn der PC schläft. Website und CLI schreiben atomar und sperren gemeinsam über `data/todos/.lock`.
Der Ordner liegt in `data/` und ist damit in der täglichen Pi-Datensicherung enthalten.

Bewusst **nicht** im Projekt-Repo: Dort liefen die Listen pro Branch/Worktree auseinander und wären bei schlafendem PC
nicht erreichbar.

## Zugriff für Claude und Codex: `xktodo`

`ops/deploy-pi.ps1` installiert `/usr/local/bin/xktodo` (Wrapper um `integrations/todo/xktodo.py`).

| Wo | Aufruf |
| --- | --- |
| Pi (Codex, Claude, Shell) | `xktodo show policegame` |
| Windows (Claude Code, Codex) | `ssh xkiela@raspberrypi xktodo show policegame` |

```
xktodo                                  Projekte mit ID, Repo-Pfad, Listen und offenen Einträgen
xktodo show <projekt> [liste] [--all]   nummerierte Einträge
xktodo add <projekt> <liste> <text>     anhängen (Liste wird bei Bedarf angelegt)
xktodo done|undo|rm <projekt> <liste> <nr>...
xktodo edit <projekt> <liste> <nr> <text>
xktodo new <projekt> <titel>
xktodo path <projekt> [liste]
--json                                  maschinenlesbar
```

`<projekt>` darf ID, Name oder Windows-Repo-Pfad (auch ein Worktree darunter) sein, `<liste>` Dateiname oder Titel.
Über ssh einen Pfad in einfache Anführungszeichen innerhalb des Befehls setzen:
`ssh xkiela@raspberrypi "xktodo show 'D:\Repository\XKWorkstation'"`.

Die globalen Agent-Anweisungen verweisen darauf: Windows `~/.claude/CLAUDE.md` und `~/.codex/AGENTS.md`,
Pi `~/.claude/CLAUDE.md` und `~/.codex/AGENTS.md` (Abschnitt „To-do-Listen“). Ein Skill kann später einfach `xktodo` aufrufen.
