"""Report referenced illustration coverage for the currently playable books."""
from __future__ import annotations

import argparse
import json
from collections import defaultdict
from pathlib import Path, PurePosixPath

ROOT = Path(__file__).resolve().parents[1]
CLEANED = ROOT / "backend/Storage/Books/CleanedData"
ART = ROOT / "backend/Storage/GameArt"
PREFIX = "/assets/game-art/"


def referenced_paths(book: dict) -> set[str]:
    paths: set[str] = set()
    meta = book.get("Meta") or {}
    if meta.get("MapPath"):
        paths.add(meta["MapPath"])
    for section in book.get("Sections", []):
        if section.get("ImagePath"):
            paths.add(section["ImagePath"])
    return paths


def disk_path(url: str) -> Path | None:
    if not url.startswith(PREFIX):
        return None
    return ART.joinpath(*url[len(PREFIX):].split("/"))


def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--book", action="append", default=[],
                    help="book filename prefix; repeat to select multiple")
    ap.add_argument("--list-missing", action="store_true")
    args = ap.parse_args()

    files = sorted(CLEANED.glob("*.json"))
    if args.book:
        files = [p for p in files if any(p.name.startswith(prefix) for prefix in args.book)]
    if not files:
        raise SystemExit("No playable CleanedData JSON files selected.")

    total = available = total_bytes = covers_present = 0
    missing_covers: list[str] = []
    missing_by_book: dict[str, list[str]] = defaultdict(list)
    for path in files:
        book = json.loads(path.read_text(encoding="utf-8"))
        refs = referenced_paths(book)
        code = path.stem[:4]
        first_ref = next((ref for ref in refs if ref.startswith(PREFIX)), None)
        slug = PurePosixPath(first_ref[len(PREFIX):]).parts[0] if first_ref else None
        cover_exists = bool(slug and any(
            (ART / slug / f"{code}{extension}").is_file()
            for extension in (".jpg", ".jpeg", ".png")
        ))
        if cover_exists:
            covers_present += 1
        else:
            missing_covers.append(code)
        found = 0
        for ref in refs:
            target = disk_path(ref)
            if target is not None and target.is_file():
                found += 1
                total_bytes += target.stat().st_size
            else:
                missing_by_book[path.name].append(ref)
        total += len(refs)
        available += found
        rate = 100.0 * found / len(refs) if refs else 100.0
        print(f"{path.stem:48} {found:4}/{len(refs):4} {rate:6.1f}%")
    print(f"TOTAL: {available}/{total} referenced assets present "
          f"({100.0 * available / total if total else 100.0:.1f}%), "
          f"{total_bytes / (1024 * 1024):.1f} MiB")
    cover_note = f"COVERS: {covers_present}/{len(files)} present"
    if missing_covers:
        cover_note += f"; page-preview fallback: {', '.join(missing_covers)}"
    print(cover_note)
    if args.list_missing:
        for book, refs in missing_by_book.items():
            print(f"\n{book}")
            for ref in sorted(refs):
                print(f"  {ref}")
    if missing_by_book:
        raise SystemExit(1)


if __name__ == "__main__":
    main()
