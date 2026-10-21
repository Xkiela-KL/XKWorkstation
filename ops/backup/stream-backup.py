# Wird per "ssh xkiela@raspberrypi python3 - < stream-backup.py > archiv.tar.gz" ausgeführt.
# Erstellt eine konsistente Sicherung, ohne auf dem Pi zu schreiben: die SQLite-DB wird über die
# Backup-API in eine In-Memory-DB kopiert, geprüft und serialisiert; alles geht als tar.gz nach stdout.
import hashlib, io, os, sqlite3, sys, tarfile, time

SRC = "/opt/homedashboard"
KEYS = os.path.expanduser("~/.aspnet/DataProtection-Keys")
STATE = ["settings.json", "monitor.json", "actionlog.json", "portfolio-lastseen.json"]

def add_bytes(tar, name, data, mode=0o600):
    info = tarfile.TarInfo(name)
    info.size = len(data)
    info.mtime = int(time.time())
    info.mode = mode
    tar.addfile(info, io.BytesIO(data))

src = sqlite3.connect(os.path.join(SRC, "data", "workstation.db"))
mem = sqlite3.connect(":memory:")
src.backup(mem)
src.close()
check = mem.execute("PRAGMA integrity_check").fetchone()[0]
if check != "ok":
    sys.exit(f"integrity_check: {check}")
users = mem.execute("SELECT COUNT(*) FROM AspNetUsers").fetchone()[0]
db = mem.serialize()
mem.close()

manifest = []
for root, dirs, files in os.walk(SRC):
    if os.path.relpath(root, SRC).split(os.sep)[0] == "data":
        continue
    for f in sorted(files):
        p = os.path.join(root, f)
        with open(p, "rb") as fh:
            manifest.append(f"{hashlib.sha256(fh.read()).hexdigest()}  ./{os.path.relpath(p, SRC)}")
manifest.sort(key=lambda l: l[66:])

out = sys.stdout.buffer
with tarfile.open(fileobj=out, mode="w|gz") as tar:
    add_bytes(tar, "data/workstation.db", db)
    for f in STATE:
        p = os.path.join(SRC, "data", f)
        if os.path.isfile(p):
            with open(p, "rb") as fh:
                add_bytes(tar, f"data/{f}", fh.read())
    if os.path.isdir(KEYS):
        for f in sorted(os.listdir(KEYS)):
            with open(os.path.join(KEYS, f), "rb") as fh:
                add_bytes(tar, f"keys/{f}", fh.read())
    add_bytes(tar, "release-manifest.sha256", ("\n".join(manifest) + "\n").encode())
    add_bytes(tar, "backup-info.txt", f"created={time.strftime('%Y-%m-%dT%H:%M:%S%z')}\nintegrity=ok\nusers={users}\n".encode(), 0o644)
