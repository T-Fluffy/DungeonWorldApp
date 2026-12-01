"""OCR text audit: per-book unknown-token baseline for the M1 readability waves.

Tokenizes the readable body text (`Clean`) of every cleaned book, classifies each
token against the vendored English word list (tools/data/english_words.txt, see its
header for provenance) plus a curated proper-noun list, and reports the damage that
the mechanical typography pass could not see: hyphen line-break fragments (`moun-`),
collapsed words (`theman`), digit/letter junk (`2g4`), and dictionary near-misses
(`lork`). Exit numbers are never part of this audit's corrections by construction —
it measures and reports, it does not rewrite anything.

    python tools/text_audit.py                       # report to stdout
    python tools/text_audit.py --book "FF02 Citadel of Chaos"
    python tools/text_audit.py --csv tools/data/unknown_tokens.csv
    python tools/text_audit.py --write-baseline tools/data/text_baseline.json
    python tools/text_audit.py --check-baseline tools/data/text_baseline.json
                                                      # exit 1 if any book's unknown
                                                      # rate regressed (W1.5 CI gate)

Token classification:
  number            digits only
  junk              letters+digits mixed, or any token with a digit inside
  known             in the word list (case-insensitive; covers SKILL/STAMINA/LUCK)
  proper noun       not known, capitalised, appears >= 3 times in the book
                    (reported for curation, never counted as damage)
  unknown           everything else -> the damage metric
"""
from __future__ import annotations

import argparse
import glob
import json
import os
import re
import sys
from collections import Counter

HERE = os.path.dirname(os.path.abspath(__file__))

TOKEN_RE = re.compile(r"[A-Za-z0-9]+(?:['\u2019][A-Za-z]+)?")
HYPHEN_BREAK_RE = re.compile(r"\b([a-z]{3,})-\s+([a-z]{3,})\b")

# Clitics that follow an apostrophe in contractions/possessives; the base must still
# be a dictionary word (or curated name) for the token to count as known.
CLITICS = {"t", "s", "re", "ve", "ll", "d", "m", "em"}

# Negation contractions whose pre-apostrophe base is not a word on its own
# ("isn't" -> "isn", "won't" -> "wo"): their apostrophe-stripped forms are known.
NEGATION_FORMS = {
    "isnt", "wasnt", "werent", "doesnt", "didnt", "dont", "hadnt", "hasnt",
    "havent", "couldnt", "wouldnt", "shouldnt", "cant", "wont", "shant", "aint",
}


def repo_root() -> str:
    d = HERE
    while True:
        if os.path.isdir(os.path.join(d, "backend", "Storage", "Books", "CleanedData")):
            return d
        parent = os.path.dirname(d)
        if parent == d:
            raise SystemExit("Run from inside the repo (CleanedData not found).")
        d = parent


def load_words() -> set[str]:
    path = os.path.join(HERE, "data", "english_words.txt")
    words: set[str] = set()
    with open(path, encoding="utf-8") as f:
        for line in f:
            line = line.strip().lower()
            if line and not line.startswith("#"):
                words.add(line)
    return words


def load_proper_nouns() -> set[str]:
    path = os.path.join(HERE, "data", "proper_nouns.txt")
    names: set[str] = set()
    if not os.path.isfile(path):
        return names
    with open(path, encoding="utf-8") as f:
        for line in f:
            line = line.strip()
            if line and not line.startswith("#"):
                names.add(line.lower())
    return names


def find_cleaned_dir() -> str | None:
    d = os.path.abspath(os.path.join(repo_root(), "backend", "Storage", "Books", "CleanedData"))
    return d if os.path.isdir(d) else None


def audit_book(path: str, words: set[str], proper_nouns: set[str]) -> dict:
    data = json.load(open(path, encoding="utf-8"))
    name = os.path.basename(path)[: -len(".json")]

    counts = Counter()
    unknown = Counter()
    proper_candidates = Counter()
    examples: dict[str, str] = {}
    hyphen_breaks = 0
    hyphen_examples: list[str] = []
    total_tokens = 0

    for section in data["Sections"]:
        clean = section.get("Clean") or ""
        if not clean:
            continue

        for match in HYPHEN_BREAK_RE.finditer(clean):
            hyphen_breaks += 1
            if len(hyphen_examples) < 5:
                start = max(0, match.start() - 30)
                hyphen_examples.append(clean[start : match.end() + 30].replace("\n", " "))

        for token in TOKEN_RE.findall(clean):
            total_tokens += 1

            # Strip a contraction or possessive clitic: "don't" -> base "don" + "t",
            # "Zagor's" -> base "zagor" + "s". The base must be known for the token to
            # be known (rstrip would also eat real trailing 's'es: "darkness" -> "darkne").
            low = token.lower()
            base, clitic = low, None
            if "'" in low or "\u2019" in low:
                stem, _, tail = low.partition("'" if "'" in low else "\u2019")
                if tail in CLITICS:
                    base, clitic = stem, tail

            if token[0].isdigit():
                # Curated mixed alphanumeric names/codes (e.g. "7th Avenue",
                # "160A") are intentional tokens, not OCR digit junk. Keep
                # genuinely uncurated forms such as "2nd" in the junk feed.
                if low in proper_nouns:
                    counts["proper noun (curated)"] += 1
                else:
                    counts["number" if token.isdigit() else "junk"] += 1
                    if not token.isdigit():
                        unknown[token] += 1
                        examples.setdefault(token, clean[:80])
                continue

            if len(token) <= 1:
                counts["single"] += 1
                continue

            stripped = low.replace("'", "").replace("\u2019", "")
            if base in words or (clitic is not None and stripped in NEGATION_FORMS):
                counts["known"] += 1
            elif base in proper_nouns:
                counts["proper noun (curated)"] += 1
            elif token[0].isupper():
                # Sentence-start capitalisation of a real word is already `known`; a
                # capitalised token that is neither in the dictionary nor curated is
                # counted as unknown damage AND listed in the curation feed — a real
                # name gets curated out of the damage metric, OCR damage like a
                # misread "The" stays counted until it is fixed.
                counts["unknown"] += 1
                unknown[token] += 1
                proper_candidates[token] += 1
                examples.setdefault(token, clean[:80])
            else:
                counts["unknown"] += 1
                unknown[token] += 1
                examples.setdefault(token, clean[:80])

    return {
        "file": name,
        "tokens": total_tokens,
        "unknown": sum(unknown.values()),
        "unknown_rate": round(sum(unknown.values()) / total_tokens, 6) if total_tokens else 0.0,
        "hyphen_breaks": hyphen_breaks,
        "hyphen_examples": hyphen_examples,
        "counts": dict(counts),
        "unknown_tokens": unknown,
        "proper_candidates": proper_candidates,
        "examples": examples,
    }


def report(results: list[dict], top: int) -> None:
    print(f"{'book':47} {'tokens':>8} {'unknown':>8} {'rate':>8} {'hyph-':>6}")
    total_u = total_t = 0
    for r in results:
        total_u += r["unknown"]
        total_t += r["tokens"]
        print(f"{r['file'][:46]:47} {r['tokens']:>8} {r['unknown']:>8} "
              f"{r['unknown_rate']:>8.4%} {r['hyphen_breaks']:>6}")
    print(f"{'TOTAL':47} {total_t:>8} {total_u:>8} "
          f"{(total_u / total_t if total_t else 0):>8.4%}")

    global_unknown: Counter = Counter()
    global_proper: Counter = Counter()
    for r in results:
        global_unknown.update(r["unknown_tokens"])
        global_proper.update(r["proper_candidates"])

    print(f"\nTop {top} unknown tokens (count across the catalogue):")
    for token, count in global_unknown.most_common(top):
        print(f"  {token:22} {count:>5}")

    print(f"\nTop {top} proper-noun candidates (curation feed, never corrected by rules):")
    for token, count in global_proper.most_common(top):
        print(f"  {token:22} {count:>5}")


def write_csv(results: list[dict], path: str) -> None:
    global_unknown: Counter = Counter()
    books_by_token: dict[str, set[str]] = {}
    examples: dict[str, str] = {}
    for r in results:
        for token, count in r["unknown_tokens"].items():
            global_unknown[token] += count
            books_by_token.setdefault(token, set()).add(r["file"])
        for token, text in r["examples"].items():
            examples.setdefault(token, text.replace(",", ";").replace("\n", " ")[:100])
    with open(path, "w", encoding="utf-8", newline="") as f:
        f.write("token,count,books,example\n")
        for token, count in global_unknown.most_common():
            f.write(f"{token},{count},{len(books_by_token[token])},\"{examples.get(token, '')}\"\n")
    print(f"\nWrote {len(global_unknown)} unknown tokens to {path}")


def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("--book", help="audit a single cleaned book by file name")
    ap.add_argument("--top", type=int, default=40, help="top tokens to list (default 40)")
    ap.add_argument("--csv", help="write the unknown-token table to this CSV")
    ap.add_argument("--write-baseline", metavar="PATH",
                    help="record per-book unknown rates as the regression baseline")
    ap.add_argument("--check-baseline", metavar="PATH",
                    help="exit 1 if any book regressed against the baseline")
    args = ap.parse_args()

    cleaned = find_cleaned_dir()
    if cleaned is None:
        raise SystemExit("CleanedData not found. Run from inside the repo.")
    files = sorted(glob.glob(os.path.join(cleaned, "*.json")))
    if args.book:
        files = [f for f in files if os.path.basename(f).startswith(args.book)]
        if not files:
            raise SystemExit(f"no cleaned book matches {args.book!r}")
    if not files:
        raise SystemExit("No cleaned books found.")

    words = load_words()
    proper_nouns = load_proper_nouns()
    results = [audit_book(f, words, proper_nouns) for f in files]

    report(results, args.top)

    if args.csv:
        write_csv(results, args.csv)

    if args.write_baseline:
        baseline = {r["file"]: r["unknown_rate"] for r in results}
        with open(args.write_baseline, "w", encoding="utf-8", newline="\n") as f:
            json.dump(baseline, f, indent=1, sort_keys=True)
            f.write("\n")
        print(f"\nBaseline written to {args.write_baseline} ({len(baseline)} books).")

    if args.check_baseline:
        with open(args.check_baseline, encoding="utf-8") as f:
            baseline: dict[str, float] = json.load(f)
        regressed = []
        for r in results:
            base = baseline.get(r["file"])
            if base is None:
                continue
            if r["unknown_rate"] > base + 1e-9:
                regressed.append((r["file"], base, r["unknown_rate"]))
        if regressed:
            print("\nREGRESSION against the baseline:")
            for name, was, now in regressed:
                print(f"  {name}: {was:.4%} -> {now:.4%}")
            sys.exit(1)
        print("\nBaseline holds: no book's unknown rate increased.")


if __name__ == "__main__":
    main()
