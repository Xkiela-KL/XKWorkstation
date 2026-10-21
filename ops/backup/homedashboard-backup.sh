#!/bin/bash
# Konsistente Sicherung der XKWorkstation-Daten auf dem Pi.
# Läuft als xkiela über homedashboard-backup.timer. Sichert:
#   - workstation.db über die SQLite-Backup-API (WAL-konsistent, mit integrity_check)
#   - die JSON-Zustände unter data/
#   - die DataProtection-Keys (ohne sie sind Cookies/Tokens nach einem Restore ungültig)
#   - ein SHA-256-Manifest der ausgelieferten Anwendung
# Nicht enthalten: /etc/xkworkstation.env (root-only, aus der Unit rekonstruierbar).
set -euo pipefail
umask 077

SRC=/opt/homedashboard
KEYS="$HOME/.aspnet/DataProtection-Keys"
DEST="$HOME/backups/homedashboard"
KEEP_DAYS=30

ts=$(date +%Y%m%d-%H%M%S)
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
mkdir -p "$work/data" "$work/keys" "$DEST"

python3 - "$SRC/data/workstation.db" "$work/data/workstation.db" <<'PY'
import sqlite3, sys
src = sqlite3.connect(sys.argv[1])
dst = sqlite3.connect(sys.argv[2])
src.backup(dst)
src.close()
result = dst.execute("PRAGMA integrity_check").fetchone()[0]
dst.close()
if result != "ok":
    sys.exit(f"integrity_check fehlgeschlagen: {result}")
PY

for f in settings.json monitor.json actionlog.json portfolio-lastseen.json; do
	[ -f "$SRC/data/$f" ] && cp -p "$SRC/data/$f" "$work/data/"
done
[ -d "$KEYS" ] && cp -p "$KEYS"/*.xml "$work/keys/"

(cd "$SRC" && find . -path ./data -prune -o -type f -print0 | sort -z | xargs -0 sha256sum) > "$work/release-manifest.sha256"

tmp="$DEST/.homedashboard-$ts.tar.gz.part"
tar -C "$work" -czf "$tmp" .
mv "$tmp" "$DEST/homedashboard-$ts.tar.gz"

find "$DEST" -maxdepth 1 -name 'homedashboard-*.tar.gz' -mtime +"$KEEP_DAYS" -delete
echo "Backup geschrieben: $DEST/homedashboard-$ts.tar.gz"
