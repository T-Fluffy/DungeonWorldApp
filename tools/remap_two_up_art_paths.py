"""Correct FF06's printed-folio image paths and clear unavailable FF16 refs.

FF06's cleaned parser output uses printed folio numbers (31–222) for ImagePath,
but the source PDF is scanned two-up; the referenced raster page is ceil(folio/2).
FF16's listed pages have no embedded raster image in its source PDF and no extracted
asset, so those stale paths are removed rather than pointing to missing files.
Only Meta.MapPath/ImagePath fields are edited; prose and graph data are asserted stable.
"""
from __future__ import annotations

import argparse
import json
import re
from pathlib import Path

FF06_FILE = "FF06 Deathtrap Dungeon.json"
FF16_FILE = "FF16 Seas of Blood.json"
FF06_PDF_PAGE_COUNT = 113
FF06_PREFIX = "/assets/game-art/ff06_deathtrap_dungeon/"
FF16_PREFIX = "/assets/game-art/ff16_seas_of_blood/"
FF16_NO_RASTER_PAGES = {
    22, 32, 42, 44, 63, 76, 78, 82, 92, 96, 101, 132, 139, 144, 171, 173,
    174, 182, 192, 213, 217, 220,
}


def load(path: Path) -> dict:
    return json.loads(path.read_text(encoding="utf-8"))


def alter(folder: Path) -> tuple[int, int]:
    ff06 = folder / FF06_FILE
    ff16 = folder / FF16_FILE
    if not ff06.is_file() or not ff16.is_file():
        raise SystemExit(f"Both target books must exist in {folder}")

    before06, before16 = load(ff06), load(ff16)
    text06, text16 = ff06.read_text(encoding="utf-8"), ff16.read_text(encoding="utf-8")

    def remap(match: re.Match[str]) -> str:
        folio, image_index = int(match.group(1)), int(match.group(2))
        pdf_page = (folio + 1) // 2
        return f'"ImagePath": "{FF06_PREFIX}p{pdf_page}_i{image_index}.png"'

    existing_pages = [
        int(page) for page in re.findall(
            r'"ImagePath": "' + re.escape(FF06_PREFIX) + r'p(\d+)_i\d+\.png"',
            text06,
        )
    ]
    if existing_pages and max(existing_pages) > FF06_PDF_PAGE_COUNT:
        text06, remapped = re.subn(
            r'"ImagePath": "' + re.escape(FF06_PREFIX) + r'p(\d+)_i(\d+)\.png"',
            remap, text06,
        )
    else:
        remapped = 0

    def clear_unavailable(match: re.Match[str]) -> str:
        nonlocal cleared
        page = int(match.group(1))
        if page in FF16_NO_RASTER_PAGES:
            cleared += 1
            return '"ImagePath": null'
        return match.group(0)

    cleared = 0
    text16, _ = re.subn(
        r'"ImagePath": "' + re.escape(FF16_PREFIX) + r'p(\d+)_i\d+\.png"',
        clear_unavailable, text16,
    )
    after06, after16 = json.loads(text06), json.loads(text16)

    # Guard against any accidental prose, reference, choice, metadata, or section edits.
    for before, after in ((before06, after06), (before16, after16)):
        for key in ("SchemaVersion", "GeneratedAtUtc", "Meta", "Rules", "Graph"):
            if before.get(key) != after.get(key):
                raise SystemExit(f"Unexpected change in {key}")
        old_sections, new_sections = before["Sections"], after["Sections"]
        if len(old_sections) != len(new_sections):
            raise SystemExit("Section count changed")
        for old, new in zip(old_sections, new_sections):
            if old["Number"] != new["Number"] or old.get("Raw") != new.get("Raw") or \
                    old.get("References") != new.get("References") or old.get("Choices") != new.get("Choices"):
                raise SystemExit(f"Non-image content changed at section {old.get('Number')}")

    ff06.write_text(text06, encoding="utf-8")
    ff16.write_text(text16, encoding="utf-8")
    return remapped, cleared


def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--data-repo", required=True, type=Path)
    args = ap.parse_args()
    root = Path(__file__).resolve().parents[1]
    local = root / "backend/Storage/Books/CleanedData"
    data_repo = args.data_repo.resolve() / "CleanedData"
    local_counts = alter(local)
    data_counts = alter(data_repo)
    if local_counts != data_counts:
        raise SystemExit(f"Local/data remap disagreement: {local_counts} != {data_counts}")
    print(f"FF06 image references remapped: {local_counts[0]}; FF16 unavailable image references cleared: {local_counts[1]}")


if __name__ == "__main__":
    main()
