# Remediation plan

_Scope: the dual-source-of-truth footgun plus the five weaknesses ranked by impact.
The "next three efforts" (art extraction, CI, readability) are folded in where they overlap;
new-book parsing (FF29+) is explicitly out of scope._

## 0. Principles

1. **`CleanedData/*.json` stays canonical.** The database is a projection, not a second truth.
   Any plan that makes the DB authoritative would double the migration surface for no gain.
2. **Active goldens are the contract.** No content change lands unless every active golden
   (currently 22) still matches and `verify_books.py` reports `ALL CLEAN`. Archived books and
   snapshots stay outside the playable gate. When an exit genuinely changes, the golden is
   re-baselined in the same commit, with the evidence in the message.
3. **No invented content.** Missing text stays missing and is reported as such; we never fill
   a gap with generated prose.
4. **Measure, then fix.** Every item below starts with a number (coverage %, unknown-token
   rate, stale rows) so "done" is falsifiable.
5. **Each milestone ships independently.** No milestone depends on a later one.

---

## P0 — Content freshness (the dual source of truth)

**Evidence.** `AdminController.IngestBook` writes `CleanedData/<Title>.json`
(`AdminController.cs:116-119`) and never touches the content tables. The importer runs only at
startup when `Books` is empty, or when someone calls `POST /api/admin/import-books`. So:
ingest a book → the reader keeps serving the previous text until a manual import or restart.

**Root cause.** Import is modelled as a one-time seed, not as a synchronisation with the files.

**Steps**

1. Add `ContentHash` (SHA-256 of the cleaned JSON) to `StoredBook`; migration `AddContentHash`.
2. Replace `SeedIfEmptyAsync` with `ContentSyncService.SyncAsync(db, cleanedDir, onlyTitle?)`:
   - hash every `CleanedData/*.json`, compare with stored hashes;
   - import books that are new or whose hash changed; delete rows whose file disappeared;
   - unchanged books are skipped (no rewrites, no golden churn).
3. Call it from `AdminController.IngestBook` **after** the cleaned file is written (sync that one
   book), and from startup for the whole catalogue (28 hashes ≈ milliseconds).
4. Add `GET /api/admin/content-status` → per book: `title`, `hashMatches`, `importedAtUtc`,
   `sections`, plus a `staleCount` summary.
5. Keep `POST /api/admin/import-books?replace=true` as the manual escape hatch.
6. Tests: unit test on a temp directory (add / modify / delete / unchanged); one integration test
   that ingests and immediately reads the new text over the API.

**Acceptance**

- After an admin ingest, `GET /api/game/{book}/{n}` returns the new text with **no restart**.
- `content-status` reports `staleCount: 0`.
- A second startup performs zero writes (hash match).
- Deleting a cleaned file removes its book from `list-books`.

**Effort:** 1–1.5 days. **Risk:** ingest becomes slightly slower (one book import ≈ 1–2 s) —
acceptable, and it can move to a background task later if it grows.

---

## W1 — Reading quality (OCR prose)

**Evidence.** The mechanical pass fixed 8,687 occurrences (`vou`, `vour`, `tum`, `sTAMINA`, …),
but the remaining damage is semantic: hyphen splits (`moun- tain`), collapsed spaces
(`theman`), digit/letter confusions in prose (`2g4`, `Malthus-4`), and dictionary misreads
(`lork` for `look`). No measurement exists for how much is left.

**Steps**

1. **Build the audit** — `tools/text_audit.py`:
   - tokenize `Clean` across every active book;
   - classify each token: number, known word (dictionary), proper noun (capitalised, ≥3
     occurrences), or unknown;
   - report per book: unknown-token rate, top unknowns with one-line contexts, and a CSV of
     every proposed replacement.
2. **Vendor a word list** — a permissively licensed English list (~80k words) under
   `tools/data/`, plus a proper-noun whitelist generated from the corpus (character and place
   names are frequent in these books and must never be "corrected").
3. **Fix in four safe waves**, each its own commit followed by a full re-clean and golden check:
   1. join hyphen line-breaks when both halves are dictionary words (`moun- tain` → `mountain`);
   2. collapse split words when the concatenation is a dictionary word;
   3. digit↔letter fixes **only in numeric contexts** and never within a `turn to N` phrase;
   4. edit-distance-1 substitutions when the candidate is ≥50× more frequent in the corpus,
      the token is lowercase, and every replacement is logged for review.
4. **Curated per-book name list** for the residual proper-noun errors the dictionary cannot judge.
5. **Guardrails as tests**:
   - references and choices unchanged (goldens),
   - no `Clean` body changes length by more than ±2% without being listed in the report,
   - the audit's unknown rate must not increase (CI step).
6. **Target:** unknown-token rate below 3% (baseline to be measured first).

**Acceptance:** all active goldens match; unknown rate reduced by an agreed margin; 20 random
sections per active book reviewed by eye; every replacement is reproducible from the report.

**Effort:** 2–4 days, incremental. **Risk:** over-correction. Mitigated by frequency thresholds,
a proper-noun whitelist, and never rewriting capitalised tokens from rules alone.

---

## W2 — Illustrations

**Evidence.** 2,193 of 3,305 referenced image paths do not exist. Ten books have no art
directory at all (Deathtrap, FF02–FF11, FF17, FF20–FF25, FF28), FF16 is missing 22 pages, and
~85 MB of art exists for books that are not ingested (FF29–FF43, FF57).

**Steps**

1. **Coverage tool** — `tools/art_coverage.py`: derive every referenced path from `CleanedData`,
   compare with `Storage/GameArt`, print per-book coverage and the missing list; exit non-zero
   under a threshold so it can gate CI.
2. **Art-only extraction that cannot move text** — add `--images-only` to the Ingestor: reuse
   the existing `ProcessedBooks` page map to render and crop images with the app's naming
   (`GameArt/<slug>/p{page}_i0.png`) **without** re-parsing sections. This is the key safety
   property: no manifests, no refs, no goldens change.
3. Run it for the ten bare books and FF16's 22 pages; verify against the coverage tool.
4. **Quality pass**: generate per-book contact sheets and tune `ArtRegionDetector` thresholds
   where crops are wrong (illustration-only pages vs text pages).
5. Decide the fate of the 85 MB of art for un-ingested books (keep with an `unused` exclusion in
   the coverage tool, or delete).
6. Add the coverage check to CI.

**Acceptance:** every ingested book ≥95% coverage (FF26's four missing sections excepted);
no text or ref changes; CI fails on regression.

**Effort:** 2–3 days (mostly extraction runtime). **Risk:** crop quality, mitigated by contact
sheets before adopting a config.

---

## W3 — Gameplay depth (from page-turner to game)

**Evidence.** `AdventureProgress` stores only `CurrentSection`, `Skill/Stamina/Luck`,
`IsComplete`. The reader's pack is in-memory (`TAKE`/`DROP` vanish on reload); "if you have the
X" conditions are never enforced; `Test your Luck` and dice tests are manual; a reload abandons
an active fight.

**Phased plan (each phase independently shippable)**

| Phase | What | Where |
| --- | --- | --- |
| 1. Run state | Add `InventoryJson`, `HistoryJson`, `FlagsJson`, `CombatJson` to `AdventureProgress` + migration; hydrate on boot, persist on save | Core / UserController |
| 2. Real inventory | `TAKE`/`DROP` write through to `UserAsset` (already has `Name`, `BookTitle`, `SectionNumber`) **and** the run inventory; `INVENTORY` reads the run; resume restores it | UserController + reader |
| 3. Conditional exits | `ContentAnalyzer` extracts structured requirements ("if you have/possess/own the X") into `Choice.RequiresItem`; reader shows the choice locked with the reason. **Warn first, enforce later** behind a flag | Cleaning + reader |
| 4. Luck tests | Capture "Test your Luck. If Lucky → A, Unlucky → B" as a structured `LuckTest`; implement `LUCK`: spend 1 LUCK, roll 2d6, navigate to the right target; disabled at LUCK 0 | Cleaning + reader |
| 5. Combat state | Persist enemy SKILL/STAMINA in the run so a reload resumes the fight instead of restarting it | reader + run state |

**Acceptance:** reload mid-run restores pack, luck and an active fight; `LUCK` always routes to
the printed target; a gated choice is visibly explained; one API-level end-to-end scenario
(open book → take item → luck test → save → reload → state intact).

**Effort:** 1–2 weeks across phases. **Risk:** heuristic requirements produce false gates —
phase 3 ships as warnings, and enforcement is opt-in per book only after review.

---

## W4 — CI and gates

**Evidence.** No CI. The golden tests skip vacuously when `CleanedData` is absent, so a CI
without data cannot catch regressions; and `dotnet test` could not run under this session's
runner at all.

**Steps**

1. `.github/workflows/backend.yml` — restore, build, `dotnet test` with a Postgres service,
   `dotnet format --verify-no-changes`.
2. `.github/workflows/frontend.yml` — `npm ci`, `npm run lint`, `tsc --noEmit`, `npm run build`.
3. `.github/workflows/docker.yml` — build the API image (push to GHCR on tags).
4. **Data-dependent gates**: a job restores the private data repo with a deploy-key secret, then
   runs `verify_books.py`, `art_coverage.py`, and a new `make_golden.py --check` (compute in
   memory, exit 1 if any snapshot would change).
5. Add `--check` to `tools/make_golden.py`.
6. Document required secrets and the fallback (run the same gates in a local container) in
   `docs/operations.md`.
7. Enable branch protection: all checks required on `main`.

**Acceptance:** a PR with one stale golden and one missing image fails; `main` is green; full
run under ~10 minutes.

**Effort:** 1–2 days. **Risk:** private-repo access from CI — the deploy key is a documented
prerequisite; without it, the workflow skips the data gates loudly rather than silently.

---

## W5 — Deployment hardening

**Evidence.** `Jwt:Key` is a committed dev value; no admin is seeded unless `ADMIN_*` env vars
are set; `compose.yaml` runs `ASPNETCORE_ENVIRONMENT=Development`; Swagger is exposed; there is
no rate limiting, no health endpoint, and no API healthcheck.

**Steps**

1. **Secrets** — remove `Jwt:Key` from `appsettings.json` (keep a placeholder + docs); fail fast
   when it is missing outside Development; add `.env.example`.
2. **Compose profiles** — a `production` profile with `ASPNETCORE_ENVIRONMENT=Production`,
   admin seeds from env, CORS from env, Swagger off.
3. **Rate limiting** on `/api/user/login` and `/register` (fixed window per IP), returning 429.
4. **Health** — `/health` (DB probe + storage writable); Docker `healthcheck` for the API;
   `depends_on: condition: service_healthy`.
5. **Migrations** — keep startup migration, add a `--migrate-only` switch and document
   "back up before deploy".
6. **Logging** — request logging with a correlation id (Serilog optional).
7. **Delivery** — document a reverse proxy (Caddy/Traefik) for TLS and static-asset caching.

**Acceptance:** the stack boots from `.env` alone; no secret in git; `/health` green; repeated
failed logins are throttled; `docs/operations.md` matches reality.

**Effort:** 2–3 days. **Risk:** low; mostly configuration plus two middleware additions.

---

## Execution order

The weakness order is by user impact; the execution order pulls one thing forward because it
protects everything else.

| Milestone | Contains | Why here | Effort |
| --- | --- | --- | --- |
| **M0** | P0 + W4 (CI skeleton) | Content freshness is a correctness bug; CI is the guardrail for every later content change | 2–3 days |
| **M1** | W1 (readability) | Biggest perceived quality gain per day; needs CI + goldens to be safe | 3–5 days |
| **M2** | W2 (illustrations) | Largest visual gap; purely mechanical once `--images-only` exists | 3–4 days |
| **M3** | W3 phases 1–3 | Turns the reader into a game; state and inventory first, gating later | 5–8 days |
| **M4** | W3 phases 4–5 + W5 | Luck/combat state, then operational hardening | 4–6 days |

Total: roughly **4–5 weeks** of focused work, with a shippable increment at every milestone.

## Out of scope (deliberately deferred)

- Parsing FF29–FF63 (35 PDFs are staged; each needs a manifest parser).
- LLM-based text correction (violates "no invented content"; the dictionary approach is auditable).
- OAuth/social login, payments, mobile-specific layout.
- Rewriting the reader UI.

## Tracking

- [x] P0.1 `ContentHash` + migration (`AddBookContentSync`, with `SourceFile` so rows map to
      their exact file and pre-sync rows fall back to title matching)
- [x] P0.2 `ContentSyncService` + startup hook (hash-aware, deletes vanished rows, zero
      writes when unchanged; `ContentSyncServiceTests` covers add/modify/delete/unchanged/
      bootstrap/single-file/duplicates/force on SQLite)
- [x] P0.3 ingest triggers sync (single-file mode, stale `Title (n).json` copies removed,
      command catalog refreshed); `content-status` endpoint added
- [x] W4.1–W4.3 workflows (`backend.yml` build+test+format with a Postgres service,
      `frontend.yml` lint+build, `docker.yml` image build + GHCR on tags)
- [x] W4.4 data-gate job + `make_golden --check` (`data-gates.yml` checks out the private
      repo with the `DATA_REPO_DEPLOY_KEY` deploy key, warns and skips when it is absent;
      `verify_books.py --gate` added alongside)
- [x] W4.7 branch protection (main requires the four workflow checks; workflows run on
      every push/PR so the contexts always exist)
- [x] W1.1 `text_audit.py` baseline (measured: **2.26% unknown tokens** catalogue-wide,
      19,162 of 848,044; per-book in `tools/data/text_baseline.json`; ~2,600 hyphen
      line-breaks inventoried as wave 1's target; 11,266 of 13,779 distinct unknowns are
      one-off noise, so the damage mass is concentrated in repeated tokens)
- [x] W1.2 dictionary + proper-noun whitelist (95,641 words vendored at
      `tools/data/english_words.txt` from wordfreq's en list at frequency ≥ 1e-7 — OCR junk
      fragments like `moun`/`vour` excluded, real rare words like `gremlin`/`crypt` kept;
      267 curated names at `tools/data/proper_nouns.txt`; capitalised damage such as
      misread `Lhe` and stat garbles like `STAMINAS` deliberately stay counted)
- [x] W1.3 wave 1 — hyphen line-break joins (`OcrHyphenJoin`): a join only fires when
      the left fragment is not a word and the concatenation is one, so printed compounds
      keep their hyphens. 544 joins across 514 sections, verified by a strict old-vs-new
      diff (Raw byte-identical, every Clean change is exactly a simulated join), all 28
      goldens unchanged, unknown rate 2.26% -> **2.18%**. Baseline re-recorded and the
      data-gates workflow now runs `text_audit.py --check-baseline` on every push
- [x] W1.3 wave 2 — single-character misreads (`OcrMisreadRepair`): fires on a lowercase
      unknown token with exactly one strong frequency-backed candidate within one
      length-preserving edit. 2,525 repairs across 1,867 sections (`oul`->`out`,
      `vourself`->`yourself`, `retum`->`return`, `belore`->`before`, `staminas`->`stamina`),
      same strict-diff verification, goldens unchanged, rate 2.18% -> **1.85%**. The
      frequency evidence is an embedded Raw-text corpus map (stable across waves,
      `tools/make_corpus_counts.py`); every replacement is logged in
      `tools/data/replacements_misread.csv`; attested below-floor real words (`gibes`,
      `thuds`) are protected. Measurement note: the plan's original wave 2 ("collapse
      split words") was REJECTED by its own dry run - the "unambiguous" merges were
      mostly misreads, fragments and below-floor real words, so splitting would have
      created damage; the misread repair consumed that mass instead
- [ ] W1.3 wave 3 — digit/letter confusion in numeric contexts (small measured mass so
      far; re-evaluate after the misread repair)
- [x] W1.4 curated repair table (`OcrCuratedRepair` + `tools/data/curated_replacements.txt`):
      capitalised misreads (`Lhe`->`The`, `Hme`->`Time`, `T'm`->`I'm`, `Tord`->`Lord`),
      stat garbles (`SEILL`->`SKILL`, `STAMINAS`->`STAMINA`), space/hyphen-split stat
      labels as phrase rows (`STAMIN A`->`STAMINA`), name variants (`Yartromo`->
      `Yaztromo`, `Svmm`->`Symm`, three `Tsietsin` wobbles), and frequency-refused
      lowercase misreads (`wilh`->`with`, `wour`->`your`, `1o`->`to`). Every row admitted
      after its contexts were eyeballed; mixed-target tokens (`youl`, `Fach`, `Fle`)
      deliberately excluded. The hyphen joiner also gained the right-fragment test
      (`con- tinue`->`continue`, `En- gineering`->`engineering`). 1,257 sections changed,
      verified by post-hoc reconstruction (zero unexplained changes), rate 1.85% ->
      **1.66%**; 22 context-confirmed real names added to the whitelist
- [ ] W1.4b residual batches: genuine merged words with space-adds (`donot`->`do not`,
      `havea`->`have a`, `Atlast`->`At last`) and whatever the next candidate review
      admits; the residue beyond that is one-off noise (11,000+ single occurrences)
- [ ] W2.1 `art_coverage.py`
- [ ] W2.2 `Ingestor --images-only`
- [ ] W2.3 extract 10 books + FF16 pages
- [ ] W3.1 run state migration
- [ ] W3.2 inventory write-through
- [ ] W3.3 `RequiresItem` + locked choices
- [ ] W3.4 `LUCK` command
- [ ] W3.5 combat persistence
- [ ] W5.1–W5.7 hardening checklist

Outstanding from P0: the API-level end-to-end test (ingest → read new text over HTTP) needs a
live PostgreSQL; it belongs with W4's CI job, which runs one as a service container.
