"""Regenerates the embedded corpus frequency map from the cleaned books' Raw text.

Raw is the parser's output and never changes across repair waves, so counting it
makes the misread-repair rule deterministic: the same catalogue always yields the
same counts, batch and single-book cleans agree, and a re-clean reproduces itself.

    python tools/make_corpus_counts.py
        -> backend/DungeonWorld.Core/Text/corpus_counts.txt.gz  (embedded resource)
"""
from __future__ import annotations

import gzip
import json
import re
from collections import Counter
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
CLEANED = ROOT / "backend/Storage/Books/CleanedData"
OUT = ROOT / "backend/DungeonWorld.Core/Text/corpus_counts.txt.gz"

TOKEN_RE = re.compile(r"[A-Za-z0-9]+")

header = (
    "# Corpus frequency map for OcrMisreadRepair: lowercase alpha-token -> count,\n"
    "# counted over the Raw text of all cleaned books (Raw is stable across repair\n"
    "# waves, so the counts - and therefore the repairs - are reproducible).\n"
    "# Regenerate with: python tools/make_corpus_counts.py\n"
)

counts: Counter[str] = Counter()
for path in sorted(CLEANED.glob("*.json")):
    data = json.loads(path.read_text(encoding="utf-8"))
    for section in data["Sections"]:
        for token in TOKEN_RE.findall(section.get("Raw") or ""):
            low = token.lower()
            if low.isalpha():
                counts[low] += 1

lines = [f"{word} {count}" for word, count in sorted(counts.items())]
payload = "\n".join([header] + lines) + "\n"
OUT.write_bytes(gzip.compress(payload.encode("utf-8"), compresslevel=9))
print(f"wrote {OUT.name}: {len(lines)} tokens, {OUT.stat().st_size:,} bytes gz")
