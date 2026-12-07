"""Fail if CleanedData and the reviewed playable-book manifest diverge."""
from __future__ import annotations

import json
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
MANIFEST = ROOT / "tools/data/playable_books.txt"
CLEANED = ROOT / "backend/Storage/Books/CleanedData"

expected = {
    line.strip()
    for line in MANIFEST.read_text(encoding="utf-8").splitlines()
    if line.strip() and not line.lstrip().startswith("#")
}
actual = {path.name for path in CLEANED.glob("*.json")}

if not expected:
    raise SystemExit("Playable catalogue manifest is empty.")
if len(expected) != sum(
    1 for line in MANIFEST.read_text(encoding="utf-8").splitlines()
    if line.strip() and not line.lstrip().startswith("#")
):
    raise SystemExit("Playable catalogue manifest contains duplicate filenames.")

missing = sorted(expected - actual)
unexpected = sorted(actual - expected)
if missing or unexpected:
    if missing:
        print("Missing active books:", *missing, sep="\n  ")
    if unexpected:
        print("Unexpected books in CleanedData:", *unexpected, sep="\n  ")
    raise SystemExit(1)

for filename in sorted(expected):
    data = json.loads((CLEANED / filename).read_text(encoding="utf-8"))
    title = data.get("Meta", {}).get("Title")
    if not title or f"{title}.json" != filename:
        raise SystemExit(f"Title/filename mismatch: {filename!r} contains {title!r}")

print(f"Playable catalogue verified: {len(expected)} books.")
