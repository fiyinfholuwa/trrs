# TRRS: Transaction Recovery and Reconciliation System

API-based implementation of the final-year project *Development and Evaluation of a Rule-Based Transaction Recovery
and Reconciliation System for Digital Payment Platforms* (Olasope Daramola Fiyinfoluwa, Miva Open University, 2026).

```
trrs-app/
├── backend/                 .NET 10 Web API + MySQL
│   ├── Trrs.sln
│   ├── db/schema.sql        MySQL schema (applied automatically at start-up)
│   └── src/
│       ├── Trrs.Core/       Rule engine, recovery + reconciliation services, data generator, simulator, evaluator
│       ├── Trrs.Api/        REST API: auth, datasets, profiles, runs, sweeps, exceptions, rules, dashboard
│       └── Trrs.Cli/        Offline runner (no database), handy for quick checks
├── frontend/                Next.js 16 (App Router, TypeScript, Recharts)
├── tools/run-test-plan.mjs  Generates the 1M-record test datasets and runs experiments E1–E8
└── TEST_PLAN.md             Test profiles, parameters, procedure and recorded results
```

## How it fits together

```
Browser ──► Next.js (port 3000) ──/api/*──► .NET API (port 5080) ──► MySQL 8
                                                │
                                                └─ background job worker: dataset generation, runs, sweeps
```

* **Datasets** are generated from a *test profile* (scenario mix, partner delays, reference noise, transient failures …)
  and written to MySQL in bulk. 1,000,000 records ≈ 1.9 million rows (transactions + partner settlement records).
* A **run** loads a dataset, replays 72 hours of scheduler ticks with the rules R1–R4, runs nightly reconciliation
  (R5–R8) at T+1 02:00, and scores the result against the ground-truth labels: recovery success rate, reconciliation
  precision/recall/F1, exception precision, reduction in manual effort, mean time to resolve, wrong reversals, status queries.
* A **sweep** replays the *same* dataset many times while varying one or two parameters, so effectiveness can be
  measured across configurations without regenerating data. Results are stored and charted.

**Generate once, simulate many times.** What is fixed in the dataset and what can change on every run:

| Fixed when the dataset is generated | Set per run (sweepable on one dataset) |
|---|---|
| Volume, data seed | Engine: max re-queries, first re-query delay, interval, backoff, escalation limit, FAILED confirmations, confirmation window, reference normalisation, **fee-aware matching, amount tolerance** |
| Scenario mix (how many pending, failed, missing, mismatched, orphan …) | Gateways: status-query timeout rate, **partner delay factor** (0.5× faster … 8× slower), plus a timeout and delay multiplier **per gateway** |
| Reference noise rate, transient-failure share, mismatch type split | Scheduler: duplicate tick rate, lost-acknowledgement rate, tick length, run seed |
| **Gateway profiles**: who settles net of fees, fee %, flat fee, cap, fee rounding, share settling late (T+2), reference noise per gateway | Rules: whatever is active in *Rules & settings*, or a **baseline rule set** (no automation, or status queries without reversal) |
| Baseline partner delay distribution, channel weights | |

The `multi_gateway` profile (used by the test plan) has four partners that behave differently: NIBSS-NIP (gross
settlement), a card processor and a POS acquirer (net of fees, fees rounded to the naira, more T+2 settlement) and
an online payment gateway (net of percentage + flat fee). These are illustrative modelling values, not any company's
published tariff; edit them on the dataset form to match your partners' real agreements. Every run reports its
metrics **per gateway** as well as overall.

Other test profiles (`unreliable_partner`, `high_failure`, …) are there if you later want a second dataset with a
different scenario mix, but they are optional. One dataset is enough for every experiment in the test plan.
* Runs can **store outcomes** (per-transaction result, exception queue, recovery actions with idempotency keys, audit
  trail) so you can browse transactions and resolve exceptions in the UI.

The same seed and parameters give the same numbers: a 1,000-record baseline run with seed 1 reproduces the
Chapter 4 result exactly (RSR 74.62 %, 73 exceptions, 343 status queries).

## Prerequisites

| Tool | Version |
|---|---|
| .NET SDK | 10.0 |
| Node.js | 20 or newer (tested on 22) |
| MySQL Server | 8.0 or newer |
| RAM | 4 GB free for 1M-record runs (the API holds one dataset in memory, ~2 GB) |

## 1. Database

For MAMP, start the MySQL server and use its default TCP settings (`127.0.0.1:8889`, user `root`, password `root`):

```sql
CREATE DATABASE trrs CHARACTER SET utf8mb4;
```

If you are not using MAMP, create a dedicated MySQL user instead:

```sql
CREATE USER 'trrs'@'localhost' IDENTIFIED BY 'choose_a_password';
GRANT ALL ON trrs.* TO 'trrs'@'localhost';

-- Optional, makes loading 1M records about twice as fast (LOAD DATA LOCAL INFILE).
-- Without it the API falls back to batched INSERTs automatically.
SET PERSIST local_infile = 1;
```

For large datasets a bigger buffer pool helps (`innodb_buffer_pool_size = 1G` in `my.ini` / `my.cnf`), but the
default 128 MB works.

## 2. Backend

Edit `backend/src/Trrs.Api/appsettings.json`, or better, put your values in `appsettings.Development.json`
(git-ignored) or environment variables:

| Setting | Meaning |
|---|---|
| `ConnectionStrings:Trrs` | MAMP default: `Server=127.0.0.1;Port=8889;Database=trrs;User ID=root;Password=root;` |
| `Trrs:TokenSecret` | Random string, 32+ characters, used to sign login tokens |
| `Trrs:SeedAdmin:Username` / `Password` | First admin account, created only when the users table is empty. Change the password after first sign-in (Users page). |
| `Trrs:BulkMode` | `auto` (default), `loaddata` or `insert` |
| `Trrs:CorsOrigins` | Only needed if the browser calls the API directly instead of through Next.js |

```bash
cd backend/src/Trrs.Api
dotnet run -c Release          # http://localhost:5080 ; check http://localhost:5080/api/health
```

On first start the API creates the tables, seeds rules R1–R4, the engine settings, the 11 built-in test
profiles and the admin account. Environment variable form on Windows PowerShell:
`$env:ConnectionStrings__Trrs="Server=…"` (double underscore for `:`).

## 3. Frontend

```bash
cd frontend
npm install
npm run dev                    # http://localhost:3000   (production: npm run build && npm start)
```

`/api/*` is forwarded to the backend by `next.config.mjs`. If the API is not on `http://localhost:5080`, set
`BACKEND_URL` (see `.env.example`) before `npm run dev` / `npm run build`.

## 4. Using it

1. Sign in (default `admin` / the password in `Trrs:SeedAdmin:Password`).
2. **Datasets** → generate your dataset once: pick a profile (normally `baseline`), set the volume (quick buttons up to 1M, maximum 2M) → *Generate*. Progress is shown live.
   Tick *Customise* to change the scenario mix, noise, delays, channel weights and default runtime conditions.
3. **Runs & sweeps** → *Single run* (tick *Store outcomes* to browse it later; the *Rule set* box runs the
   current-practice baselines from Section 2.2.10) or *Parameter sweep* (presets for re-query budget, timeouts,
   partner slowness, reversal guard, fee tolerance, normalisation, interval/backoff, idempotency stress, seed variance).
   Each run page shows results by gateway, exception-queue quality by priority, and the manual workload.
4. Open a sweep to see each metric charted against the parameter, with mean ± sd when repeats > 1, and *Export CSV*
   for your report. **Compare runs** puts any runs side by side.
5. **Exception queue** and **Transactions** show a stored run: filter by type, outcome or scenario, open a transaction
   to see its partner records, recovery actions and audit trail, and resolve cases (written to the audit log).
6. **Rules & settings** (admin): edit priorities, conditions and actions, disable rules, change thresholds. Conditions
   may use `$SettingName` tokens, which read the engine settings when a run starts. Each run stores a copy of the rules and
   settings it ran with.

Roles: **admin** (everything), **analyst** (generate, run, resolve exceptions, custom profiles), **viewer** (read only).

## 5. Running the full test plan

With the API running:

```bash
node tools/run-test-plan.mjs --password "<admin password>"            # one 1,000,000-record multi-gateway dataset, E0–E10, ~20 min
node tools/run-test-plan.mjs --volume 100000 --password "<…>"         # quicker version
node tools/run-test-plan.mjs --only E2,E3 --password "<…>"            # selected experiments
```

Results go to `test-results/summary.md` (Markdown tables) and `test-results/results.json`. Every sweep also appears
in the UI. See `TEST_PLAN.md` for what each experiment measures and the results recorded during development.

## API reference (all under `/api`, bearer token required except login and health)

| Method & path | Purpose | Role |
|---|---|---|
| `POST /auth/login` · `GET /auth/me` · `POST /auth/change-password` | Sign-in and account | any |
| `GET/POST /users` · `PUT /users/{id}` | User management | admin |
| `GET /meta` | Facts, operators, actions, sweepable parameters, delay profiles, defaults | any |
| `GET /dashboard` | Counts, latest run, exception queue summary, recent runs, active jobs | any |
| `GET/POST /profiles` · `GET/PUT/DELETE /profiles/{name}` | Test profiles (built-ins are read-only) | analyst |
| `GET/POST /datasets` · `GET/DELETE /datasets/{id}` · `GET /datasets/{id}/stats` | Datasets (generation and delete run as jobs) | analyst |
| `GET /datasets/{id}/transactions?runId&status&scenario&channel&outcome&q&page` | Paged ledger, joined with a run's outcomes | any |
| `GET /datasets/{id}/transactions/{txId}?runId` | Transaction, partner records, actions, exceptions, audit trail | any |
| `GET/POST /runs` · `GET/DELETE /runs/{id}` · `GET /runs/compare?ids=1,2` | Runs | analyst |
| `GET/POST /sweeps` · `GET /sweeps/{id}` | Sweeps with per-point mean and sd | analyst |
| `GET /runs/{id}/exceptions` · `GET /runs/{id}/exceptions/summary` · `POST /exceptions/{id}/resolve` | Exception queue | analyst |
| `GET/POST /rules` · `PUT/DELETE /rules/{code}` · `POST /rules/reset` · `POST /rules/validate` | Rules | admin |
| `GET/PUT /settings` | Engine settings | admin |
| `GET /jobs` · `GET /jobs/{id}` | Background job progress | any |

`backend/src/Trrs.Api/Trrs.Api.http` has ready-made example requests.

## Troubleshooting

* **`Loading local data is disabled`** in the API log: harmless, the API switched to INSERTs. Enable `local_infile`
  (step 1) for faster loading.
* **Out of memory on 1M+ runs**: close other programs or test at 500,000 records. Only one job runs at a time.
* **Login works but pages are empty**: the frontend cannot reach the API. Check `BACKEND_URL` and `/api/health`.
* **Port in use**: change `Urls` in `appsettings.json` (and `BACKEND_URL`), or `npm run dev -- -p 3001`.
* A job interrupted by stopping the API is marked *failed* on the next start. Delete that dataset or run and start it again.
