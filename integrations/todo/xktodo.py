#!/usr/bin/env python3
"""xktodo – To-do-Listen der XKWorkstation-Projekte für Claude, Codex und Menschen.

Die Listen liegen als Markdown auf dem Raspberry Pi unter /opt/homedashboard/data/todos/<projekt-id>/<liste>.md
und sind dieselben, die https://workplace.xkiela.dev unter Projects → To-dos anzeigt.

Auf dem Pi:      xktodo show policegame
Unter Windows:   ssh xkiela@raspberrypi xktodo show policegame

Befehle:
  xktodo [projects]                      Projekte (ID, Name, Repo-Pfad) mit ihren Listen und offenen Einträgen
  xktodo show <projekt> [liste] [--all]  Einträge nummeriert anzeigen (ohne --all nur offene, wenn es viele sind)
  xktodo add <projekt> <liste> <text>    Eintrag anhängen (Liste wird bei Bedarf angelegt)
  xktodo done <projekt> <liste> <nr>...  Einträge abhaken          xktodo undo …  wieder öffnen
  xktodo edit <projekt> <liste> <nr> <text>                         Text eines Eintrags ändern
  xktodo rm <projekt> <liste> <nr>...    Einträge entfernen
  xktodo new <projekt> <titel>           Leere Liste anlegen
  xktodo path <projekt> [liste]          Pfad der Datei(en) ausgeben

<projekt> darf die ID (policegame), der Name oder der Windows-Repo-Pfad sein (auch ein Worktree darunter).
<liste> darf der Dateiname (bugs) oder der Titel sein. --json gibt maschinenlesbar aus.
"""
import fcntl
import json
import os
import re
import sys
import tempfile
import unicodedata

ROOT = os.environ.get("XKTODO_ROOT") or os.path.normpath(
    os.path.join(os.path.dirname(os.path.realpath(__file__)), "..", "..", "data", "todos"))
ID_RE = re.compile(r"^[a-z0-9][a-z0-9._-]{0,63}$", re.I)
ITEM_RE = re.compile(r"^\s*[-*]\s+\[([ xX])\]\s?(.*)$")
MAX_TEXT = 500


class Fail(Exception):
    pass


def valid_id(s):
    return bool(s) and ID_RE.match(s) is not None and ".." not in s


def slugify(title):
    s = title.strip().lower().replace("ä", "ae").replace("ö", "oe").replace("ü", "ue").replace("ß", "ss")
    s = "".join(c for c in unicodedata.normalize("NFD", s) if unicodedata.category(c) != "Mn")
    s = re.sub(r"-{2,}", "-", "".join(c if ("a" <= c <= "z" or "0" <= c <= "9") else "-" for c in s)).strip("-")
    s = s[:40].rstrip("-")
    return s or "liste"


def read_lines(path):
    with open(path, encoding="utf-8") as f:
        lines = f.read().replace("\r\n", "\n").split("\n")
    if lines and lines[-1] == "":
        lines.pop()
    return lines


def write_lines(path, lines):
    data = ("\n".join(lines).rstrip("\n") + "\n").encode("utf-8")
    fd, tmp = tempfile.mkstemp(prefix="." + os.path.basename(path) + ".", suffix=".tmp", dir=os.path.dirname(path))
    try:
        with os.fdopen(fd, "wb") as f:
            f.write(data)
            f.flush()
            os.fsync(f.fileno())
        os.replace(tmp, path)
    except BaseException:
        try:
            os.unlink(tmp)
        except OSError:
            pass
        raise


class Lock:
    """Gleiche Sperre wie die Website (FileShare.None auf <root>/.lock nutzt unter Linux flock)."""

    def __enter__(self):
        os.makedirs(ROOT, exist_ok=True)
        self.f = open(os.path.join(ROOT, ".lock"), "a+")
        fcntl.flock(self.f, fcntl.LOCK_EX)
        return self

    def __exit__(self, *a):
        fcntl.flock(self.f, fcntl.LOCK_UN)
        self.f.close()


def parse(lines):
    title = next((l[2:].strip() for l in lines if l.startswith("# ")), None)
    items = []
    for l in lines:
        m = ITEM_RE.match(l)
        if m:
            items.append({"nr": len(items) + 1, "text": m.group(2).strip(), "done": m.group(1) != " "})
    return title, items


def registered_projects():
    try:
        with open(os.path.join(ROOT, "projects.json"), encoding="utf-8") as f:
            return [p for p in json.load(f) if valid_id(p.get("id", ""))]
    except (OSError, ValueError):
        return []


def all_projects():
    projects = {p["id"].lower(): p for p in registered_projects()}
    if os.path.isdir(ROOT):
        for d in sorted(os.listdir(ROOT)):
            if valid_id(d) and os.path.isdir(os.path.join(ROOT, d)) and d.lower() not in projects:
                projects[d.lower()] = {"id": d, "name": d, "repoRoot": ""}
    return list(projects.values())


def norm_path(p):
    return p.replace("/", "\\").rstrip("\\").lower()


def resolve_project(arg):
    projects = all_projects()
    a = arg.strip()
    for p in projects:
        if p["id"].lower() == a.lower() or p.get("name", "").lower() == a.lower():
            return p["id"]
    if "\\" in a or "/" in a or ":" in a:
        target = norm_path(a)
        best = None
        for p in projects:
            root = norm_path(p.get("repoRoot") or "")
            if root and (target == root or target.startswith(root + "\\")) and (best is None or len(root) > len(best[1])):
                best = (p["id"], root)
        if best:
            return best[0]
    # Ohne Anführungszeichen per ssh übergeben verliert der Pfad seine Backslashes (D:RepositoryX) – trotzdem zuordnen.
    flat = re.sub(r"[\\/]", "", a).lower()
    for p in projects:
        root = re.sub(r"[\\/]", "", p.get("repoRoot") or "").lower()
        if root and ":" in a and flat.startswith(root):
            return p["id"]
    if valid_id(a) and (not registered_projects() or os.path.isdir(project_dir(a.lower()))):
        return a.lower()
    known = ", ".join(p["id"] for p in projects) or "keine"
    raise Fail(f"Projekt „{arg}“ unbekannt. Bekannte Projekte: {known}")


def project_dir(pid):
    return os.path.join(ROOT, pid)


def list_files(pid):
    d = project_dir(pid)
    if not os.path.isdir(d):
        return []
    return sorted(f[:-3] for f in os.listdir(d) if f.endswith(".md") and valid_id(f[:-3]))


def load(pid, slug):
    lines = read_lines(os.path.join(project_dir(pid), slug + ".md"))
    title, items = parse(lines)
    return {"project": pid, "list": slug, "title": title or slug, "items": items,
            "open": sum(1 for i in items if not i["done"])}


def resolve_list(pid, arg, create=False):
    slugs = list_files(pid)
    a = arg.strip()
    for s in slugs:
        if s.lower() == a.lower():
            return s
    for s in slugs:
        if load(pid, s)["title"].lower() == a.lower():
            return s
    if slugify(a) in slugs:
        return slugify(a)
    if create:
        return create_list(pid, a)
    raise Fail(f"Liste „{arg}“ gibt es in {pid} nicht. Vorhanden: {', '.join(slugs) or 'keine'}")


def clean(text, maxlen=MAX_TEXT):
    t = " ".join(text.replace("\r", " ").replace("\n", " ").split())
    if not t:
        raise Fail("Text darf nicht leer sein.")
    if len(t) > maxlen:
        raise Fail(f"Text ist zu lang (höchstens {maxlen} Zeichen).")
    return t


def create_list(pid, title):
    title = clean(title, 80)
    with Lock():
        os.makedirs(project_dir(pid), exist_ok=True)
        base = slugify(title)
        slug, n = base, 2
        while os.path.exists(os.path.join(project_dir(pid), slug + ".md")):
            slug, n = f"{base}-{n}", n + 1
        write_lines(os.path.join(project_dir(pid), slug + ".md"), [f"# {title}", ""])
    return slug


def edit(pid, slug, change):
    path = os.path.join(project_dir(pid), slug + ".md")
    with Lock():
        lines = read_lines(path)
        change(lines)
        write_lines(path, lines)
    return load(pid, slug)


def item_index(lines, nr):
    n = 0
    for i, l in enumerate(lines):
        if ITEM_RE.match(l):
            n += 1
            if n == nr:
                return i
    raise Fail(f"Eintrag {nr} gibt es nicht.")


def fmt_item(line, mark=None, text=None):
    m = ITEM_RE.match(line)
    indent = line[: len(line) - len(line.lstrip())]
    return f"{indent}- [{mark if mark is not None else m.group(1)}] {(text if text is not None else m.group(2)).strip()}"


def numbers(args):
    try:
        nrs = sorted({int(a) for a in args}, reverse=True)
    except ValueError:
        raise Fail("Eintragsnummern müssen Zahlen sein (siehe xktodo show).")
    if not nrs:
        raise Fail("Mindestens eine Eintragsnummer angeben.")
    return nrs


def print_list(l, show_all, as_json):
    if as_json:
        return
    print(f"## {l['title']}  ({l['open']} offen, {len(l['items']) - l['open']} erledigt)  [{l['project']}/{l['list']}]")
    items = l["items"]
    hidden = 0
    if not show_all and len(items) > 30:
        hidden = sum(1 for i in items if i["done"])
        items = [i for i in items if not i["done"]]
    if not items:
        print("  (keine offenen Einträge)" if hidden else "  (leer)")
    for i in items:
        print(f"  {i['nr']:>3}. [{'x' if i['done'] else ' '}] {i['text']}")
    if hidden:
        print(f"  … {hidden} erledigte ausgeblendet (--all zeigt alle)")


def main(argv):
    as_json = "--json" in argv
    show_all = "--all" in argv
    args = [a for a in argv if a not in ("--json", "--all")]
    if args and args[0] in ("-h", "--help", "help"):
        print(__doc__)
        return 0
    cmd = args[0] if args else "projects"
    rest = args[1:]

    if cmd == "projects":
        out = []
        for p in all_projects():
            lists = [load(p["id"], s) for s in list_files(p["id"])]
            out.append({**p, "lists": [{"list": l["list"], "title": l["title"], "open": l["open"], "total": len(l["items"])} for l in lists]})
        if as_json:
            print(json.dumps(out, ensure_ascii=False, indent=2))
            return 0
        if not out:
            print("Keine Projekte bekannt (projects.json fehlt noch – die Website schreibt sie, sobald der Orchestrator Daten liefert).")
        for p in out:
            repo = f"  {p['repoRoot']}" if p.get("repoRoot") else ""
            print(f"{p['id']}  ({p.get('name', p['id'])}){repo}")
            for l in p["lists"]:
                print(f"    {l['list']}: {l['title']} – {l['open']} offen / {l['total']}")
            if not p["lists"]:
                print("    (keine To-do-Liste)")
        return 0

    if not rest:
        raise Fail("Projekt fehlt. Hilfe: xktodo --help")
    pid = resolve_project(rest[0])

    if cmd in ("show", "list", "ls"):
        slugs = [resolve_list(pid, rest[1])] if len(rest) > 1 else list_files(pid)
        lists = [load(pid, s) for s in slugs]
        if as_json:
            print(json.dumps(lists, ensure_ascii=False, indent=2))
        elif not lists:
            print(f"{pid}: keine To-do-Liste. Anlegen: xktodo new {pid} <titel>")
        for i, l in enumerate(lists):
            if i:
                print()
            print_list(l, show_all, as_json)
        return 0

    if cmd == "path":
        slugs = [resolve_list(pid, rest[1])] if len(rest) > 1 else list_files(pid)
        print("\n".join(os.path.join(project_dir(pid), s + ".md") for s in slugs) or project_dir(pid))
        return 0

    if cmd == "new":
        if len(rest) < 2:
            raise Fail("Titel fehlt: xktodo new <projekt> <titel>")
        slug = create_list(pid, " ".join(rest[1:]))
        print(f"Liste angelegt: {pid}/{slug}")
        return 0

    if len(rest) < 2:
        raise Fail("Liste fehlt. Hilfe: xktodo --help")

    if cmd == "add":
        slug = resolve_list(pid, rest[1], create=True)
        text = clean(" ".join(rest[2:]))

        def change(lines):
            idx = [i for i, l in enumerate(lines) if ITEM_RE.match(l)]
            if len(idx) >= 500:
                raise Fail("Höchstens 500 Einträge pro Liste.")
            if idx:
                lines.insert(idx[-1] + 1, "- [ ] " + text)
            else:
                while lines and lines[-1] == "":
                    lines.pop()
                lines.extend(["", "- [ ] " + text])
        l = edit(pid, slug, change)
        print(f"Hinzugefügt als Nr. {len(l['items'])} in {pid}/{slug}")
        return 0

    slug = resolve_list(pid, rest[1])
    if cmd in ("done", "undo", "rm"):
        nrs = numbers(rest[2:])

        def change(lines):
            for nr in nrs:
                i = item_index(lines, nr)
                if cmd == "rm":
                    del lines[i]
                else:
                    lines[i] = fmt_item(lines[i], "x" if cmd == "done" else " ")
        l = edit(pid, slug, change)
    elif cmd == "edit":
        if len(rest) < 4:
            raise Fail("xktodo edit <projekt> <liste> <nr> <text>")
        nr, text = numbers(rest[2:3])[0], clean(" ".join(rest[3:]))
        l = edit(pid, slug, lambda lines: lines.__setitem__(item_index(lines, nr), fmt_item(lines[item_index(lines, nr)], text=text)))
    else:
        raise Fail(f"Unbekannter Befehl „{cmd}“. Hilfe: xktodo --help")
    if as_json:
        print(json.dumps(l, ensure_ascii=False, indent=2))
    else:
        print_list(l, show_all, False)
    return 0


if __name__ == "__main__":
    try:
        sys.stdout.reconfigure(encoding="utf-8")
    except AttributeError:
        pass
    try:
        sys.exit(main(sys.argv[1:]))
    except Fail as e:
        print(f"xktodo: {e}", file=sys.stderr)
        sys.exit(2)
