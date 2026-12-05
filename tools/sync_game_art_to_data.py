"""Copy only the active 22 books' referenced art into the private data repo."""
from __future__ import annotations

import argparse
import json
import shutil
from pathlib import Path, PurePosixPath

ROOT = Path(__file__).resolve().parents[1]
CLEANED = ROOT / "backend/Storage/Books/CleanedData"
SOURCE = ROOT / "backend/Storage/GameArt"
PREFIX = "/assets/game-art/"


def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--data-repo", required=True, type=Path)
    ap.add_argument("--dry-run", action="store_true")
    args = ap.parse_args()
    destination = args.data_repo.resolve() / "GameArt"
    if destination.exists() and any(destination.rglob("*")):
        raise SystemExit(f"Refusing to overwrite an existing data-repo GameArt tree: {destination}")

    refs: set[str] = set()
    for book_path in sorted(CLEANED.glob("*.json")):
        data = json.loads(book_path.read_text(encoding="utf-8"))
        meta = data.get("Meta") or {}
        if meta.get("MapPath"):
            refs.add(meta["MapPath"])
        refs.update(
            section["ImagePath"]
            for section in data.get("Sections", [])
            if section.get("ImagePath")
        )

    copied = total_bytes = 0
    for url in sorted(refs):
        if not url.startswith(PREFIX):
            raise SystemExit(f"Unexpected non-game-art reference: {url}")
        relative = PurePosixPath(url[len(PREFIX):])
        if relative.is_absolute() or ".." in relative.parts:
            raise SystemExit(f"Unsafe image reference: {url}")
        source = SOURCE.joinpath(*relative.parts)
        target = destination.joinpath(*relative.parts)
        if not source.is_file():
            raise SystemExit(f"Referenced local image is missing: {source}")
        copied += 1
        total_bytes += source.stat().st_size
        if not args.dry_run:
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(source, target)

    print(f"{'Would copy' if args.dry_run else 'Copied'} {copied} referenced art files "
          f"({total_bytes / (1024 * 1024):.1f} MiB) into {destination}")


if __name__ == "__main__":
    main()
