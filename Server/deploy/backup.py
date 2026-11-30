"""Copies the live database safely (SQLite's own backup, WAL included), checks the copy, keeps the last 14."""
import datetime
import glob
import os
import sqlite3

SOURCE = "/var/lib/safehouse/safehouse.db"
FOLDER = "/var/backups/safehouse"
name = datetime.datetime.now(datetime.timezone.utc).strftime("safehouse-%Y%m%d-%H%M%S.db")
part = os.path.join(FOLDER, name + ".part")
source = sqlite3.connect(f"file:{SOURCE}?mode=rw", uri=True)
copy = sqlite3.connect(part)
source.backup(copy)
if copy.execute("PRAGMA integrity_check").fetchone()[0] != "ok":
    raise SystemExit("the backup is damaged")
copy.close()
source.close()
os.rename(part, os.path.join(FOLDER, name))
for old in sorted(glob.glob(os.path.join(FOLDER, "safehouse-*.db")))[:-14]:
    os.remove(old)
print("saved", name)
