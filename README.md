# ⚔️ Dungeon World

> *"Where steel meets shadow, and legends are forged in the ink of the abyss."*

![Dungeon World](social-preview.png)

**Dungeon World** is a full-stack web application that digitizes Fighting Fantasy-style gamebook PDFs and lets you play them in a dark-fantasy, atmospheric UI — with real accounts, saved adventures, an inventory, and a growing command language.

It is a single monorepo composed of two applications that talk over HTTP:

```
┌──────────────────────────────┐      /api      ┌──────────────────────────────────────────────┐
│   frontend/  (React + Vite)  │ ◄────────────► │   backend/  (.NET 10 + ASP.NET Core Web API)   │
│   The playable dark-fantasy  │                │   PDF ingestion engine + user/game REST API    │
│   client (Chronicle, Profile)│                │                                              │
└──────────────────────────────┘                │   ├─ DungeonWorld.API           (controllers) │
       │ Vite dev proxy                         │   ├─ DungeonWorld.Infrastructure (parsers,    │
       ▼                                        │   │                               EF Core)    │
  5173 (frontend)                               │   ├─ DungeonWorld.Core           (domain)     │
                                                │   └─ DungeonWorld.Tests          (xUnit)      │
                                                └──────────────┬───────────────────────────────┘
                                                               │
                                              ┌────────────────▼────────────────┐
                                              │  PostgreSQL 16 (dungeonworld)    │
                                              └─────────────────────────────────┘
```

---

## 📦 Repository Layout

| Path | What it is | Read more |
| --- | --- | --- |
| [`frontend/`](frontend/) | React 19 + Vite + Tailwind client — accounts, PDF "Ritual" ingestion, Chronicle reader, character profile | [frontend/README.md](frontend/README.md) |
| [`backend/`](backend/) | .NET 10 Clean-Architecture API — PDF → structured JSON engine, layout-aware parsers, EF Core/PostgreSQL persistence, user & game endpoints | [backend/Readme.md](backend/Readme.md) |
| `compose.yaml` | Root Docker Compose that runs all three services together (Postgres + API + frontend) | — |

## 🚀 Quick Start (Docker)

```bash
docker compose up -d --build
```

That brings up the entire stack:

| Service | URL | Notes |
| --- | --- | --- |
| **frontend** | http://localhost:5173 | The web app |
| **backend** | http://localhost:8080 | REST API + Swagger UI at `/swagger` |
| **postgres** | localhost:5433 | DB `dungeonworld` · user `dw_user` · password `dw_password` |

Then: **Register** an account → visit the **Ritual** to upload a gamebook PDF (the backend parses it automatically) → open the **Chronicle** to start playing.

## 📸 Preview

Live screenshots captured from the app (logged-in session):

| Home | Login | Register |
| --- | --- | --- |
| ![Home](demo/1-home.png) | ![Login](demo/2-login.png) | ![Register](demo/3-register.png) |

| Soul (Profile) | Summon (Ritual) | Chronicle (Reader) |
| --- | --- | --- |
| ![Soul](demo/4-soul.png) | ![Summon](demo/5-summon.png) | ![Chronicle](demo/6-chronicle.png) |

| Chronicle Gameplay |
| --- |
| ![Gameplay](demo/7-Gameplay.png) |

## ✨ Recent Updates

- **.NET 10 + self-contained container build** — every backend project targets `net10.0` with EF Core 10, Npgsql 10 and Swashbuckle 10, and the Dockerfile builds on `sdk:10.0` / `aspnet:10.0`. Restore is scoped to the API project, so a clean checkout builds without the (git-ignored) solution file.
- **Playable catalogue** — 22 books remain active and match their 22 golden graph snapshots. Six books with materially incomplete or damaged text are reversibly archived in the private data repository; their exclusion reasons are documented there.
- **Book Library** — search/filter the 22 playable titles, see the supplied `FFxx` cover art (opening-page fallback for FF28, whose cover is not present), preview the introduction and gameplay features, and start or continue a saved run. Archived-book runs remain preserved but hidden from the playable list.
- **Honest missing-section handling** — the reader detects `features.missingText`, says so instead of printing the parser's placeholder, and never counts such a section as an ending (it used to award a medallion for a blank page).
- **Chronicle command language** — `LOOK`, `GO <n>`, `INVENTORY`, `SAVE`, `RESET`, `LOGOUT`, and a formatted `HELP` guide. `RESET` tears the chronicle back to section 1 and re-seals progress; `LOGOUT` plays a cinematic parting ritual before severing the session.
- **Book switcher & grimoire slider** — switch bound adventures from the Chronicle header slider or the feed's "Switch Grimoire" dropdown (auto-saves the current run first).
- **Streamlined Chronicle layout** — left column shows the current section's illustration, the center feed is the terminal, and objectives/equipment sit on the right; the navigation docked directly beneath the command bar.
- **Image-path fix** — double-page books now map illustrations to their *physical* PDF page, fixing broken `/assets/game-art/...` references for existing books (patched in place).

## 🧱 What Each Part Does

### Backend — the engine (`.NET 10`)
- Parses gamebook PDFs into structured JSON (sections, choices, illustrations, map) using PdfPig, with automatic **single-page vs double-page layout detection** and a parser factory that picks the right engine.
- Serves the parsed books through a REST API (`/api/game`, `/api/admin`), with section illustrations served statically at `/assets/game-art`.
- Handles player accounts and progression: PBKDF2-hashed auth, profiles, subscriptions, achievements, assets, and per-book adventure saves — persisted in **PostgreSQL via EF Core**.
- Ships with an xUnit test suite covering layout detection, parser regressions, per-book golden
  graph snapshots and a body-structure gate, plus `tools/verify_books.py` for a per-book audit.
- Includes an optional Python **ML_Pipeline** (`pdf_to_images.py`) that renders PDFs to 300-DPI image datasets for OCR/CNN training.

### Frontend — the adventure (React + Vite)
- Fully themed dark-fantasy UI (fog, torchlight, vignette, custom gothic type) with real login/register wired to the backend.
- **The Ritual**: a drag-and-drop "grimoire summoning" screen that uploads a PDF and triggers ingestion.
- **The Chronicle**: a terminal-style reader that plays the book section-by-section — choices, combat prompts, illustrations, and a command language (`GO 42`, `LOOK`, `INVENTORY`, `SAVE`, `RESET`, `LOGOUT`, `HELP`). A grimoire slider and "Switch Grimoire" dropdown let you change books mid-session (auto-saving first).
- **The Profile**: character silhouette, stat bars, a 16-slot Traveler's Pack, saved adventures with resume + progress bars, and earned "Medallion" achievements.
- Cinematic **RitualLoading** (on sign-in) and **LogoutLoading** (parting ritual with randomized farewell phrases) screens.
- Session and character data persist across reloads via `localStorage`.

## 🛠️ Developing Without Docker

Each half runs independently — full instructions in its own README:

```bash
# Backend (needs a local PostgreSQL on port 5433)
cd backend && dotnet run --project DungeonWorld.API

# Frontend (proxies /api → localhost:8080)
cd frontend && npm install && npm run dev
```

## 🧪 Testing

```bash
cd backend && dotnet test DungeonWorldBackend.sln   # xUnit parser/layout suite
cd frontend && npm run lint                          # ESLint
```

The suite includes per-book golden graph snapshots and a body-structure gate. Both compare
against `backend/Storage/Books/CleanedData`, which is git-ignored, so they **pass vacuously on a
clone without book data** — run them where the cleaned books are present to get the real signal.
`python tools/verify_books.py` prints the per-book reachability/dangling/missing report, and
`python tools/make_golden.py <book>` re-baselines a snapshot after an intentional graph change.

## 🗺️ Roadmap

The active catalogue contains 22 playable books; six books are preserved in an excluded archive for possible future recovery. What follows is the sequenced plan from [`docs/remediation-plan.md`](docs/remediation-plan.md), ordered by user-visible impact per day. Each milestone ships on its own, and every change lands through CI: four workflows (backend suite, frontend lint+build, Docker image, data gates against the private book-data repo) must be green on `main`, which is branch-protected with all four checks required.

### Completed

- [x] PDF ingestion → structured, playable game data
- [x] Real user auth + profiles backed by PostgreSQL
- [x] Chronicle reader with section navigation & commands
- [x] Character sheet with pack, achievements, and saved adventures
- [x] Persist chronicle saves to the backend from the reader (`SAVE` / auto-save / book switching)
- [x] .NET 10 service with a self-contained container build
- [x] 22-book playable catalogue — each active book on its golden graph and structure-gated; six excluded books archived privately
- [x] **M0 — Content freshness + CI** — the database now follows the cleaned JSON: a hash-based sync imports changed books, deletes vanished ones, and performs zero writes when nothing moved, so an ingest is readable with no restart (`GET /api/admin/content-status` reports per-book freshness). Four CI workflows gate every push, and `main` requires all four.

### The milestones ahead

- [ ] **M1 — Reading quality.** The active 22-book set has a measured unknown-token rate of 0.319% (1,940 / 608,252); unreadable scan residue and uncertain spellings remain documented rather than guessed. FF24 is archived, so its intentional cipher is no longer in the playable baseline.
- [x] **M2 — Illustrations (active catalogue).** 2,529 of 2,529 referenced raster assets are present for the 22 playable books. `tools/art_coverage.py` enforces coverage; `DungeonWorld.Ingestor --images-only` extracts only images referenced by active CleanedData without reparsing or changing sections.
- [ ] **M3 — Gameplay depth.** Turn the reader into a game: run state survives reloads (inventory, history, flags, active combat persisted to the server), `TAKE`/`DROP` write through to the profile pack, and "if you have the X" choices appear locked with a stated reason instead of silently lying in wait.
- [ ] **M4 — Luck, combat & hardening.** `LUCK` spends a point and routes to the printed target; an interrupted fight resumes instead of restarting; and deployment grows teeth — no committed secrets, a production compose profile, rate limiting on auth, and a `/health` probe.

Not tracked here: FF26 §§14–17 (recoverable only from an external transcription — that spread is absent from the scan), parsing FF29+ (35 PDFs are staged; each needs its own manifest parser), and ML-assisted layout correction via the ML_Pipeline (deferred until the catalogue's quality work above has landed).

---

*Crafted in the shadows by Halloul Tarek — Dungeon World (2026)*
