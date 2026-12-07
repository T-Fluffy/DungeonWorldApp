"""Copy only the active 22 books' referenced art into the private data repo."""
from __future__ import annotations

import argparse
import filecmp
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

    refs: set[str] = set()
    covers: list[tuple[str, Path]] = []
    for book_path in sorted(CLEANED.glob("*.json")):
        data = json.loads(book_path.read_text(encoding="utf-8"))
        meta = data.get("Meta") or {}
        book_refs = set()
        if meta.get("MapPath"):
            book_refs.add(meta["MapPath"])
        book_refs.update(
            section["ImagePath"]
            for section in data.get("Sections", [])
            if section.get("ImagePath")
        )
        refs.update(book_refs)
        first_ref = next((p for p in book_refs if p.startswith(PREFIX)), None)
        code = book_path.stem[:4]
        if first_ref and code.startswith("FF"):
            slug = PurePosixPath(first_ref[len(PREFIX):]).parts[0]
            cover_dir = SOURCE / slug
            matches = [
                p for p in cover_dir.glob(f"{code}.*")
                if p.suffix.lower() in {".jpg", ".jpeg", ".png"} and p.is_file()
            ]
            if len(matches) > 1:
                raise SystemExit(f"Multiple {code} cover files in {cover_dir}: {matches}")
            if matches:
                covers.append((slug, matches[0]))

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
            if target.exists():
                if not filecmp.cmp(source, target, shallow=False):
                    raise SystemExit(f"Refusing to overwrite a different data-repo asset: {target}")
            else:
                shutil.copy2(source, target)

    covers_copied = covers_bytes = 0
    for slug, source in covers:
        target = destination / slug / source.name
        covers_copied += 1
        covers_bytes += source.stat().st_size
        if not args.dry_run:
            target.parent.mkdir(parents=True, exist_ok=True)
            if target.exists():
                if not filecmp.cmp(source, target, shallow=False):
                    raise SystemExit(f"Refusing to overwrite a different cover: {target}")
            else:
                shutil.copy2(source, target)

    print(f"{'Would copy' if args.dry_run else 'Copied'} {copied} referenced art files "
          f"({total_bytes / (1024 * 1024):.1f} MiB) and {covers_copied} cover files "
          f"({covers_bytes / (1024 * 1024):.1f} MiB) into {destination}")
    cover_codes = {path.stem[:4] for _, path in covers}
    missing_codes = [
        path.stem[:4] for path in sorted(CLEANED.glob("*.json"))
        if path.stem[:4] not in cover_codes
    ]
    if missing_codes:
        print(f"Cover fallback needed for {len(missing_codes)} playable book(s): "
              f"{', '.join(missing_codes)}")


if __name__ == "__main__":
    main()
