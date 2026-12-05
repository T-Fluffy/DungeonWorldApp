"""Move the six excluded catalogue books into reversible archives.

The private data repository remains the source of truth for book JSON. This
script moves its excluded JSONs out of CleanedData (so startup sync removes
them from the playable DB) and moves the corresponding local files/goldens
into archive folders. It refuses to overwrite an existing archive.
"""
from __future__ import annotations

import argparse
import json
import shutil
import subprocess
from pathlib import Path

EXCLUDED = {
    "FF17": "56% unreachable sections and substantial OCR residue",
    "FF20": "48% unreachable sections and substantial OCR residue",
    "FF21": "high text damage plus a significant unreachable portion",
    "FF24": "intentional cipher text, high text damage, and many unreachable sections",
    "FF25": "highest unknown-token rate in the catalogue",
    "FF26": "source scan omits §§14–17 and four combat entries remain incomplete",
}


def jsons(folder: Path) -> list[Path]:
    return sorted(folder.glob("*.json"))


def book_prefix(path: Path) -> str:
    return path.name[:4]


def check_clean(repo: Path) -> None:
    result = subprocess.run(
        ["git", "status", "--porcelain"],
        cwd=repo, capture_output=True, text=True, check=True,
    )
    if result.stdout.strip():
        raise SystemExit(f"Data repository has local changes; refusing to move files:\n{result.stdout}")


def move_set(source: Path, archive: Path, expected_count: int) -> list[Path]:
    files = jsons(source)
    selected = [p for p in files if book_prefix(p) in EXCLUDED]
    if len(files) != 28 or len(selected) != len(EXCLUDED):
        raise SystemExit(
            f"Expected 28 source JSONs and 6 exclusions in {source}; "
            f"found {len(files)} and {len(selected)}."
        )
    if len(jsons(archive)) or archive.exists() and any(archive.iterdir()):
        raise SystemExit(f"Archive is not empty; refusing to overwrite: {archive}")
    archive.mkdir(parents=True, exist_ok=True)
    for path in selected:
        shutil.move(str(path), str(archive / path.name))
    remaining = jsons(source)
    if len(remaining) != expected_count:
        raise SystemExit(f"Post-move count in {source}: expected {expected_count}, got {len(remaining)}")
    return selected


def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--data-repo", required=True, type=Path,
                    help="clean private DungeonWorldApp-Data clone")
    ap.add_argument("--dry-run", action="store_true")
    args = ap.parse_args()

    root = Path(__file__).resolve().parents[1]
    local_clean = root / "backend/Storage/Books/CleanedData"
    local_archive = root / "backend/Storage/Books/CleanedDataExcluded"
    golden_dir = root / "backend/DungeonWorld.Tests/GoldenGraphs"
    golden_archive = root / "backend/DungeonWorld.Tests/GoldenGraphsExcluded"
    data_repo = args.data_repo.resolve()
    data_clean = data_repo / "CleanedData"
    data_archive = data_repo / "CleanedDataExcluded"

    check_clean(data_repo)
    for folder in (local_clean, data_clean):
        files = jsons(folder)
        if len(files) != 28 or {book_prefix(p) for p in files if book_prefix(p) in EXCLUDED} != set(EXCLUDED):
            raise SystemExit(f"Unexpected catalogue contents in {folder}")
    if local_archive.exists() and any(local_archive.iterdir()):
        raise SystemExit(f"Local archive is not empty: {local_archive}")
    if data_archive.exists() and any(data_archive.iterdir()):
        raise SystemExit(f"Data archive is not empty: {data_archive}")
    if golden_archive.exists() and any(golden_archive.iterdir()):
        raise SystemExit(f"Golden archive is not empty: {golden_archive}")

    golden_by_file: dict[str, Path] = {}
    for golden in golden_dir.glob("*.refs.json"):
        data = json.loads(golden.read_text(encoding="utf-8"))
        golden_by_file[data["file"]] = golden
    excluded_files = {
        p.name for p in jsons(local_clean) if book_prefix(p) in EXCLUDED
    }
    missing = excluded_files - set(golden_by_file)
    if missing:
        raise SystemExit(f"Goldens not found for excluded books: {sorted(missing)}")

    print("Archive plan:")
    for prefix, reason in EXCLUDED.items():
        name = next(p.name for p in jsons(local_clean) if book_prefix(p) == prefix)
        print(f"  {name} — {reason}")
    print(f"  local CleanedData: {local_clean} -> {local_archive}")
    print(f"  data CleanedData:  {data_clean} -> {data_archive}")
    print(f"  goldens:           {golden_dir} -> {golden_archive}")
    if args.dry_run:
        print("Dry run only; no files moved.")
        return

    move_set(local_clean, local_archive, 22)
    move_set(data_clean, data_archive, 22)
    golden_archive.mkdir(parents=True, exist_ok=True)
    for name in sorted(excluded_files):
        shutil.move(str(golden_by_file[name]), str(golden_archive / golden_by_file[name].name))

    readme = data_repo / "README.md"
    text = readme.read_text(encoding="utf-8")
    old = (
        "`CleanedData/` — all 28 canonical books (FF01–FF28), the full current catalogue:\n"
        "11,219 of 11,223 section bodies present (FF26 §§14–17 are absent from the source\n"
        "PDF and cannot be recovered locally). Every book matches its golden graph snapshot\n"
        "and the structure gate in the public repo's test suite."
    )
    new = (
        "`CleanedData/` — the 22-book playable catalogue. The six excluded books are kept\n"
        "reversibly in `CleanedDataExcluded/`; see its README for per-book reasons. Only\n"
        "JSONs in `CleanedData/` are imported into the playable database."
    )
    if old not in text:
        raise SystemExit(f"Could not find expected catalogue paragraph in {readme}; archive moves completed, README needs manual update.")
    readme.write_text(text.replace(old, new, 1), encoding="utf-8")
    archive_readme = data_archive / "README.md"
    archive_readme.write_text(
        "# Archived, not currently playable\n\n"
        "These six cleaned JSON books are preserved for future recovery but are intentionally "
        "outside `CleanedData/`, so the API does not import or list them.\n\n"
        + "\n".join(f"- **{prefix}:** {reason}." for prefix, reason in EXCLUDED.items())
        + "\n",
        encoding="utf-8",
    )
    golden_readme = golden_archive / "README.md"
    golden_readme.write_text(
        "# Archived graph goldens\n\n"
        "These six graph snapshots correspond to books archived from the playable catalogue. "
        "They are kept outside `GoldenGraphs/`, whose embedded resources and local gates cover "
        "only the active 22-book catalogue.\n",
        encoding="utf-8",
    )
    print("Archived six books, six graph goldens, and updated the private data-repo catalogue note.")


if __name__ == "__main__":
    main()
