# TRRS Test Plan

How the Transaction Recovery and Reconciliation System is tested, why each test was chosen (with reference to
Chapter Two), and the results recorded on the development machine. All effectiveness tests use **one dataset of
1,000,000 records** spread over four payment gateways. The dataset is generated once and then replayed under
different configurations.

## 1. Basis in the literature (Chapter Two)

| Test | Grounding in Chapter Two | Where below |
|---|---|---|
| Labelled ground truth, defined metrics, repeated runs, controlled experiments | Design science research requires rigorous evaluation (Hevner et al., 2004; Peffers et al., 2007), §2.3.4 | §2–§4, E1 |
| Measures grouped by system, information and service quality and net benefits | DeLone & McLean (2003), Table 2.2 | §3, §7 |
| Matching accuracy, precision and recall | Chew & Robinson (2012), §2.4.2 | E0, E6, E10 |
| Comparison with existing approaches | Munoz et al. (2025) compared with an industry tool; current practices in §2.2.10 | **E0 baselines B1–B5** |
| Different gateways, net settlement and fee tolerances, shared references (session ID, RRN) | §2.2.1, §2.2.4 | **Gateway profiles, E0 per-gateway tables, E10** |
| Every failure state and status class, including provisional FAILED and "not found" | Table 2.1, §2.2.2, §2.2.3, §2.2.11 | Dataset scenarios (§2), E3, E4 |
| Reference formatting defects | §2.2.3 (data quality in files) | E6 |
| Long tail of slow partners | Bailis & Ghodsi (2013), §2.4.3 | E3, E8 |
| Duplicates, retries and failure scenarios | Idempotency §2.2.6; Daraghmi et al. (2022) tested normal and failure scenarios | E7, F11 |
| Prioritised exception queue | Cha et al. (2026), capacity-aware triage, §2.4.4 | **E0 exception-queue quality** |
| User acceptance | Technology Acceptance Model (Davis, 1989), §2.3.2 | §6: questionnaire (to be carried out with users) |

## 2. Test data: one dataset, four gateways

Profile `multi_gateway`, 1,000,000 records, data seed 7: 990,000 internal transactions and 925,000 partner settlement
records (1,915,000 rows, written to MySQL in 92 s). Every record carries a ground-truth label used only for scoring.

| Scenario | Records | What happened | Correct handling |
|---|---:|---|---|
| Clean | 816,472 | Succeeded and settled on time | Reconciled, no exception |
| PendingThenSuccess | 50,000 | Pending; partner later confirms success (10 % first answer FAILED for 20–40 min) | R2 mark success |
| DebitedFailed | 50,000 | Customer debited, transfer failed | R3 reverse |
| MissingSettledLate | 28,528 | Success, but the partner settles it in the T+2 file (base 1.5 % plus each gateway's late share) | Missing at T+1 → R2 |
| MissingActuallyFailed | 15,000 | Marked success, partner actually failed | Missing at T+1 → R3 reverse |
| Mismatch | 20,000 | Real amount difference (50 %) or status contradiction (50 %) | R8 mismatch exception |
| NeverConfirmed | 10,000 | Partner never gives a final answer | R4 escalate |
| Orphan | 10,000 | Partner settled a reference we do not have | R7 orphan exception |

Recoverable (counted in RSR): 143,528. Anomalies in total: 183,528.

### Gateway profiles

The four partners differ the way Sections 2.2.1 and 2.2.4 describe. **The fee figures are illustrative modelling
values, not any company's published tariff**; they can be replaced with real partner agreements on the dataset form.

| Gateway (channel) | Shared reference | Settlement | Late (T+2) share | Reference noise | Timeouts | Answer speed |
|---|---|---|---:|---:|---|---|
| NIBSS-NIP (transfer) | Session ID | Gross | 0.5 % | 1.0 % | 1× base rate | 1× |
| Card processor | RRN | Net of 1.5 %, cap ₦2,000, fee rounded to ₦ | 3.0 % | 2.0 % | 0.8× | 1.5× slower |
| POS acquirer (PTSP) | RRN / terminal ref | Net of 0.5 %, cap ₦1,000, fee rounded to ₦ | 2.0 % | 5.0 % | 2× | 2× slower |
| Online payment gateway | Gateway reference | Net of 1.5 % + ₦100, cap ₦2,000, exact | 1.0 % | 0.5 % | 0.5× | 0.75× (faster) |

## 3. Metrics

| Metric | Definition | Better | D&M dimension |
|---|---|---|---|
| RSR, recovery success rate | Recoverable records resolved correctly by the rules ÷ recoverable records | higher | Information quality |
| Recon precision / recall / F1 | Discrepancy detection at T+1 against the ground truth | higher | Information quality |
| Exception precision | Exceptions that genuinely needed a person ÷ exceptions raised | higher | Service quality |
| Manual cases | Exceptions raised + anomalies left unresolved with no exception (people must find those too) | lower | Net benefits |
| PRMI, reduction in manual effort | (Anomalies − manual cases) ÷ anomalies; negative means more manual cases than real anomalies (false alarms) | higher | Net benefits |
| MTRT | Mean minutes from detection to automatic resolution | lower | Service quality |
| Wrong reversals | R3 reversals of transactions that really succeeded | lower | Information quality |
| TSQ calls / timeouts | Status queries sent to the partner, and how many timed out | lower | System quality |
| Duplicate reversals blocked, max reversals per transaction | Idempotency (must never exceed 1) | ≤ 1 | System quality |
| Precision by priority | Share of High / Medium exceptions that genuinely needed a person | higher | Service quality |

## 4. Parameters varied on the same dataset

| Parameter | Reference value | What it models |
|---|---:|---|
| `engine.MaxRequeries` | 3 | R1 status-query budget before R4 escalates |
| `engine.FirstRequeryAfterMinutes` / `RequeryIntervalMinutes` / `RequeryBackoff` | 5 / 10 / 2 | When status queries are sent |
| `engine.EscalateAfterMinutes` | 1440 | R4 hard time limit |
| `engine.FailedConfirmations` / `FailedConfirmWindowMinutes` | 2 / 15 | R3 reversal guard |
| `engine.NormaliseReferences` | on | Reference cleaning before matching |
| `engine.FeeAwareMatching` / `AmountToleranceKobo` | on / 100 | Expect gross − agreed fee; accept differences up to ₦1 |
| `runtime.TimeoutRate` (× per-gateway multiplier) | 0.10 | Share of status queries that time out |
| `runtime.PartnerDelayFactor` (× per-gateway multiplier) | 1 | Slow or fast partners |
| `runtime.DuplicateTickRate` / `LostAckRate` | 0.05 / 0.05 | Overlapping workers; lost reversal replies |
| Rule set | R1–R4 | Or the baseline rule sets in E0 |

The **reference configuration** is the stored defaults plus fee-aware matching with a ₦1 tolerance (justified by E10).

## 5. Experiments and recorded results

Recorded on the development machine (2 vCPU, 8 GB RAM, MySQL 8.0.46 with its default 128 MB buffer pool) with
`node tools/run-test-plan.mjs`: 105 runs on the same 1M-record dataset in 12.2 minutes. Every sweep is also stored in
the application (Runs & sweeps → Sweeps) with charts and CSV export; every run page shows its per-gateway results.

### E0. Current practice vs TRRS (baselines from Section 2.2.10)

**Design.** Five runs on the same data. B1–B3 model the current practices in Section 2.2.10; B4 and B5 are TRRS.

* **B1, fully manual:** no rules; files compared exactly, as in a spreadsheet (no reference cleaning, no fee awareness).
* **B2, scripts and scheduled queries:** status queries with automatic confirmation of successes and escalation, but reversals left to people; exact matching.
* **B3, general-purpose reconciliation software:** cleaned, fee-aware matching with ₦1 tolerance, but no recovery actions.
* **B4, TRRS** with the reference configuration; **B5, TRRS tuned** (5 re-queries, 45-minute confirmation window).

| Code | Approach | RSR % | Recon P % | Recon R % | Recon F1 % | Resolved automatically | Exceptions | Unresolved, no exception | Manual cases | PRMI % | MTRT min | Wrong rev. | TSQ calls |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| B1 | Fully manual (no automation, exact spreadsheet matching) | 0.00 | 10.42 | 99.73 | 18.87 | 0 | 643,756 | 153,734 | 797,490 | -334.53 | – | 0 | 0 |
| B2 | Scripts: status queries and auto-confirm, reversals manual, exact matching | 26.77 | 10.05 | 99.73 | 18.26 | 80,487 | 758,962 | 0 | 758,962 | -313.54 | 1.23 | 0 | 386,714 |
| B3 | Reconciliation software: cleaned, fee-aware matching, no recovery | 0.00 | 100.00 | 99.99 | 100.00 | 0 | 29,996 | 153,528 | 183,524 | 0.00 | – | 0 | 0 |
| B4 | TRRS, default settings | 71.34 | 100.00 | 99.99 | 100.00 | 104,369 | 81,132 | 0 | 81,132 | 55.79 | 18.77 | 1,977 | 366,246 |
| B5 | TRRS, tuned (5 re-queries, 45-min window) | 90.04 | 100.00 | 99.99 | 100.00 | 129,289 | 54,297 | 0 | 54,297 | 70.41 | 54.15 | 62 | 500,097 |

**Finding.** Exact, fee-unaware matching (B1, B2) buries operators in false alarms: about 760,000–800,000 manual cases
for 183,528 real anomalies, because every fee-netted settlement looks like a mismatch. Recall is high but precision
is about 10 %. Reconciliation software (B3) fixes matching (precision 100 %) but leaves every anomaly to people
(PRMI 0 %). Only the integrated engine reduces the work: TRRS cuts manual cases to 81,132 (−56 %) with default
settings and 54,297 (−70 %) when tuned, while recovering 71 % and 90 % of recoverable transactions without a person.
This is the gap identified in Section 2.6: matching and recovery are only effective together.

### Results by gateway

**B4, TRRS, reference configuration**

| Gateway | Transactions | Recoverable | RSR % | Recon P % | Recon R % | Recon F1 % | Exceptions | Exc. prec. % | Manual cases | PRMI % | MTRT min | Wrong rev. | TSQ calls | Timeouts |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| NIBSS-NIP | 246,820 | 33,525 | 72.89 | 100.00 | 100.00 | 100.00 | 19,093 | 53.12 | 19,093 | 56.14 | 20.23 | 139 | 87,546 | 8,765 |
| Card processor | 247,987 | 38,921 | 72.02 | 100.00 | 100.00 | 100.00 | 20,894 | 51.97 | 20,894 | 57.29 | 17.14 | 857 | 96,021 | 7,647 |
| POS acquirer (PTSP) | 247,287 | 36,431 | 60.10 | 100.00 | 100.00 | 100.00 | 24,565 | 44.82 | 24,565 | 47.13 | 18.32 | 981 | 96,381 | 19,012 |
| Online payment gateway | 247,906 | 34,651 | 80.90 | 100.00 | 99.98 | 99.99 | 16,580 | 60.09 | 16,580 | 62.84 | 19.52 | 0 | 86,298 | 4,151 |

**B5, TRRS, tuned**

| Gateway | Transactions | Recoverable | RSR % | Recon P % | Recon R % | Recon F1 % | Exceptions | Exc. prec. % | Manual cases | PRMI % | MTRT min | Wrong rev. | TSQ calls | Timeouts |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| NIBSS-NIP | 246,820 | 33,525 | 91.75 | 100.00 | 100.00 | 100.00 | 12,769 | 78.34 | 12,769 | 70.66 | 56.53 | 0 | 119,198 | 11,866 |
| Card processor | 247,987 | 38,921 | 90.96 | 100.00 | 100.00 | 100.00 | 13,522 | 73.97 | 13,522 | 72.36 | 50.64 | 0 | 130,314 | 10,435 |
| POS acquirer (PTSP) | 247,287 | 36,431 | 83.62 | 100.00 | 100.00 | 100.00 | 15,996 | 63.08 | 15,996 | 65.57 | 59.62 | 62 | 135,358 | 26,778 |
| Online payment gateway | 247,906 | 34,651 | 94.09 | 100.00 | 99.98 | 99.99 | 12,010 | 82.96 | 12,010 | 73.08 | 50.58 | 0 | 115,227 | 5,741 |

**Finding.** Reconciliation is equally accurate across all four gateways once fees and rounding are handled
(F1 ≥ 99.99 %). Recovery is not: the POS acquirer, with twice the timeouts and slower answers, recovers least
(60 % default, 84 % tuned) and causes most of the remaining wrong reversals. The fast, reliable online gateway
recovers most (81 % / 94 %). Tuning lifts every gateway, but the weakest partner sets the limit, so a provider may
want per-gateway settings, for example a longer confirmation window for POS.

### Exception-queue quality

| Run | Group | Cases | Genuinely needed a person % |
|---|---|---:|---:|
| B4 | Priority High | 31,973 | 100.00 |
| B4 | Priority Medium | 49,159 | 20.34 |
| B4 | Orphan | 10,000 | 100.00 |
| B4 | Mismatch | 21,973 | 100.00 |
| B4 | UnknownStatus | 49,159 | 20.34 |
| B4 | Share of genuinely needed cases marked High | | 76.18 |
| B5 | Priority High | 30,058 | 100.00 |
| B5 | Priority Medium | 24,239 | 41.26 |
| B5 | Orphan | 10,000 | 100.00 |
| B5 | Mismatch | 20,058 | 100.00 |
| B5 | UnknownStatus | 24,239 | 41.26 |
| B5 | Share of genuinely needed cases marked High | | 75.04 |

**Finding.** Every High-priority case (mismatches and orphans) genuinely needed a person. Medium-priority cases
(unknown status after the re-query budget) are mostly recoverable transactions that ran out of time: only 20 % needed
a person with default settings and 41 % when tuned. Operators with limited capacity should work the High queue
first, which matches the capacity-aware triage argument of Cha et al. (2026). Raising the re-query budget is the
most effective way to shrink the Medium queue.

### E1. Repeatability

**Design.** Reference configuration with five runtime seeds (seeds change which queries time out, which ticks overlap and which acknowledgements are lost; the data is identical).

**Finding.** Spread is tiny at this volume: RSR 71.29 % ± 0.05 (sd), PRMI 55.75 % ± 0.04, MTRT 18.8 min. Differences above about 0.3 percentage points in the other experiments are real effects.

Sweep #33, 5 runs in 28 s.

| runtime.Seed | RSR % | Recon P % | Recon R % | Recon F1 % | Exc. prec. % | Manual cases | PRMI % | MTRT min | Wrong rev. | TSQ calls |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| 1 | 71.34 | 100.00 | 99.99 | 100.00 | 51.73 | 81,132 | 55.79 | 18.77 | 1,977 | 366,246 |
| 2 | 71.26 | 100.00 | 99.99 | 100.00 | 51.68 | 81,253 | 55.73 | 18.76 | 1,998 | 366,290 |
| 3 | 71.31 | 100.00 | 99.99 | 100.00 | 51.68 | 81,181 | 55.77 | 18.77 | 1,958 | 366,382 |
| 4 | 71.22 | 100.00 | 99.99 | 100.00 | 51.65 | 81,300 | 55.70 | 18.76 | 1,996 | 366,396 |
| 5 | 71.33 | 100.00 | 99.99 | 100.00 | 51.69 | 81,149 | 55.78 | 18.75 | 1,946 | 366,204 |

### E2. Re-query budget × gateway timeout rate

**Design.** `engine.MaxRequeries` ∈ {1,2,3,4,5,6,8} × `runtime.TimeoutRate` ∈ {0.05,0.1,0.2,0.4} (each gateway's own multiplier still applies): 28 runs.

**Finding.** The re-query budget is the strongest lever: RSR rises from 28 % (1 re-query) to 71 % (3, default), 90 % (5) and 97 % (8); manual cases fall from 143,000 to 44,000. The cost is time and partner load: MTRT 1.8 → 81 min and status queries 154,000 → 503,000. Timeouts hurt most when the budget is small (budget 3: RSR 74 % → 51 % from 5 % to 40 % timeouts; budget 8: 98 % → 87 %). With 1–2 re-queries no reversal ever happens, because R3 needs two FAILED answers at least 15 minutes apart.

Sweep #34, 28 runs in 218 s.

| engine.MaxRequeries | runtime.TimeoutRate | RSR % | Recon P % | Recon R % | Recon F1 % | Exc. prec. % | Manual cases | PRMI % | MTRT min | Wrong rev. | TSQ calls |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| 1 | 0.05 | 29.53 | 100.00 | 99.99 | 100.00 | 28.34 | 141,134 | 23.10 | 1.82 | 0 | 153,528 |
| 1 | 0.1 | 27.91 | 100.00 | 99.99 | 100.00 | 27.88 | 143,465 | 21.83 | 1.83 | 0 | 153,528 |
| 1 | 0.2 | 24.66 | 100.00 | 99.99 | 100.00 | 27.00 | 148,125 | 19.29 | 1.87 | 0 | 153,528 |
| 1 | 0.4 | 18.26 | 100.00 | 99.99 | 100.00 | 25.42 | 157,316 | 14.28 | 1.97 | 0 | 153,528 |
| 2 | 0.05 | 38.59 | 100.00 | 99.99 | 100.00 | 31.21 | 128,140 | 30.18 | 4.77 | 0 | 264,619 |
| 2 | 0.1 | 37.78 | 100.00 | 99.99 | 100.00 | 30.93 | 129,303 | 29.55 | 5.00 | 0 | 266,922 |
| 2 | 0.2 | 35.55 | 100.00 | 99.99 | 100.00 | 30.19 | 132,497 | 27.81 | 5.43 | 0 | 271,611 |
| 2 | 0.4 | 28.65 | 100.00 | 99.99 | 100.00 | 28.09 | 142,397 | 22.41 | 5.97 | 0 | 280,673 |
| 3 | 0.05 | 74.04 | 100.00 | 99.99 | 100.00 | 54.63 | 77,256 | 57.91 | 18.92 | 2,207 | 362,864 |
| 3 | 0.1 | 71.34 | 100.00 | 99.99 | 100.00 | 51.73 | 81,132 | 55.79 | 18.77 | 1,977 | 366,246 |
| 3 | 0.2 | 65.48 | 100.00 | 99.99 | 100.00 | 46.37 | 89,540 | 51.21 | 18.58 | 1,527 | 374,307 |
| 3 | 0.4 | 51.08 | 100.00 | 99.99 | 100.00 | 36.94 | 110,216 | 39.95 | 18.25 | 722 | 393,245 |
| 4 | 0.05 | 83.87 | 100.00 | 99.99 | 100.00 | 66.81 | 63,150 | 65.59 | 25.35 | 2,194 | 407,936 |
| 4 | 0.1 | 82.65 | 100.00 | 99.99 | 100.00 | 64.67 | 64,898 | 64.64 | 26.28 | 1,976 | 415,465 |
| 4 | 0.2 | 78.89 | 100.00 | 99.99 | 100.00 | 59.10 | 70,289 | 61.70 | 27.94 | 1,545 | 432,257 |
| 4 | 0.4 | 64.67 | 100.00 | 99.99 | 100.00 | 44.90 | 90,700 | 50.58 | 29.81 | 727 | 472,587 |
| 5 | 0.05 | 90.31 | 100.00 | 99.99 | 100.00 | 78.26 | 53,908 | 70.63 | 34.50 | 2,190 | 439,056 |
| 5 | 0.1 | 89.60 | 100.00 | 99.99 | 100.00 | 76.42 | 54,917 | 70.08 | 36.17 | 1,972 | 448,560 |
| 5 | 0.2 | 86.90 | 100.00 | 99.99 | 100.00 | 70.68 | 58,802 | 67.96 | 39.60 | 1,563 | 471,318 |
| 5 | 0.4 | 73.48 | 100.00 | 99.99 | 100.00 | 52.21 | 78,065 | 57.46 | 44.63 | 760 | 532,499 |
| 6 | 0.05 | 93.81 | 100.00 | 99.99 | 100.00 | 86.35 | 48,877 | 73.37 | 44.84 | 2,209 | 460,784 |
| 6 | 0.1 | 93.39 | 100.00 | 99.99 | 100.00 | 84.90 | 49,479 | 73.04 | 47.45 | 2,010 | 471,435 |
| 6 | 0.2 | 91.68 | 100.00 | 99.99 | 100.00 | 80.02 | 51,937 | 71.70 | 53.74 | 1,565 | 498,312 |
| 6 | 0.4 | 79.48 | 100.00 | 99.99 | 100.00 | 58.73 | 69,451 | 62.16 | 65.11 | 795 | 580,138 |
| 8 | 0.05 | 97.54 | 100.00 | 99.99 | 100.00 | 96.92 | 43,530 | 76.28 | 76.52 | 2,192 | 491,027 |
| 8 | 0.1 | 97.43 | 100.00 | 99.99 | 100.00 | 96.12 | 43,689 | 76.19 | 81.27 | 1,997 | 502,973 |
| 8 | 0.2 | 96.87 | 100.00 | 99.99 | 100.00 | 93.44 | 44,495 | 75.76 | 97.89 | 1,582 | 534,642 |
| 8 | 0.4 | 87.16 | 100.00 | 99.99 | 100.00 | 69.77 | 58,418 | 68.17 | 138.14 | 761 | 651,115 |

### E3. Partner slowness × re-query budget

**Design.** `runtime.PartnerDelayFactor` ∈ {0.5,1,2,4,8} × `engine.MaxRequeries` ∈ {3,5}, applied on top of each gateway's own delay multiplier.

**Finding.** Slower partners lower RSR steeply with the default budget (80 % at 0.5× → 37 % at 8×); a budget of 5 holds up better (95 % → 63 %). Wrong reversals rise from about 100 to about 4,500 once delays double, because transient FAILED answers then outlast the 15-minute confirmation window (Section 2.2.11, provisional failure codes).

Sweep #35, 10 runs in 74 s.

| runtime.PartnerDelayFactor | engine.MaxRequeries | RSR % | Recon P % | Recon R % | Recon F1 % | Exc. prec. % | Manual cases | PRMI % | MTRT min | Wrong rev. | TSQ calls |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| 0.5 | 3 | 80.11 | 100.00 | 99.99 | 100.00 | 58.52 | 68,542 | 62.65 | 18.29 | 115 | 350,681 |
| 0.5 | 5 | 94.60 | 100.00 | 99.99 | 100.00 | 84.00 | 47,746 | 73.98 | 30.64 | 112 | 412,935 |
| 1 | 3 | 71.34 | 100.00 | 99.99 | 100.00 | 51.73 | 81,132 | 55.79 | 18.77 | 1,977 | 366,246 |
| 1 | 5 | 89.60 | 100.00 | 99.99 | 100.00 | 76.42 | 54,917 | 70.08 | 36.17 | 1,972 | 448,560 |
| 2 | 3 | 60.30 | 100.00 | 99.99 | 100.00 | 45.48 | 96,978 | 47.16 | 19.12 | 4,110 | 383,112 |
| 2 | 5 | 81.68 | 100.00 | 99.99 | 100.00 | 67.05 | 66,284 | 63.88 | 41.59 | 4,447 | 490,464 |
| 4 | 3 | 47.59 | 100.00 | 99.99 | 100.00 | 38.60 | 115,215 | 37.22 | 18.47 | 4,474 | 397,162 |
| 4 | 5 | 73.27 | 100.00 | 99.99 | 100.00 | 57.41 | 78,352 | 57.31 | 48.61 | 4,989 | 536,456 |
| 8 | 3 | 36.91 | 100.00 | 99.99 | 100.00 | 34.04 | 130,544 | 28.87 | 16.21 | 4,440 | 404,250 |
| 8 | 5 | 63.39 | 100.00 | 99.99 | 100.00 | 48.64 | 92,544 | 49.58 | 56.15 | 5,019 | 577,663 |

### E4. Reversal guard

**Design.** `engine.FailedConfirmations` ∈ {1,2,3} × `engine.FailedConfirmWindowMinutes` ∈ {0,15,30,45}.

**Finding.** Reversing on one FAILED answer is fastest (MTRT 9.1 min) but makes 4,998 wrong reversals. The default (2 answers, 15 min) cuts this to 1,977. A 45-minute window removes wrong reversals entirely, but with only 3 re-queries that span is never reached, so nothing is reversed and RSR falls to 44 %. The window and the re-query budget must be tuned together (E9 and baseline B5).

Sweep #36, 12 runs in 68 s.

| engine.FailedConfirmations | engine.FailedConfirmWindowMinutes | RSR % | Recon P % | Recon R % | Recon F1 % | Exc. prec. % | Manual cases | PRMI % | MTRT min | Wrong rev. | TSQ calls |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| 1 | 0 | 77.65 | 100.00 | 99.99 | 100.00 | 62.43 | 72,074 | 60.73 | 9.13 | 4,998 | 283,721 |
| 1 | 15 | 77.65 | 100.00 | 99.99 | 100.00 | 62.43 | 72,074 | 60.73 | 9.13 | 4,998 | 283,721 |
| 1 | 30 | 77.65 | 100.00 | 99.99 | 100.00 | 62.43 | 72,074 | 60.73 | 9.13 | 4,998 | 283,721 |
| 1 | 45 | 77.65 | 100.00 | 99.99 | 100.00 | 62.43 | 72,074 | 60.73 | 9.13 | 4,998 | 283,721 |
| 2 | 0 | 71.65 | 100.00 | 99.99 | 100.00 | 54.89 | 80,680 | 56.04 | 13.42 | 4,286 | 335,717 |
| 2 | 15 | 71.34 | 100.00 | 99.99 | 100.00 | 51.73 | 81,132 | 55.79 | 18.77 | 1,977 | 366,246 |
| 2 | 30 | 62.70 | 100.00 | 99.99 | 100.00 | 44.63 | 93,536 | 49.03 | 16.60 | 1,749 | 366,246 |
| 2 | 45 | 44.00 | 100.00 | 99.99 | 100.00 | 33.23 | 120,372 | 34.41 | 9.22 | 0 | 366,246 |
| 3 | 0 | 60.99 | 100.00 | 99.99 | 100.00 | 43.25 | 95,985 | 47.70 | 16.11 | 1,517 | 366,246 |
| 3 | 15 | 60.99 | 100.00 | 99.99 | 100.00 | 43.25 | 95,985 | 47.70 | 16.11 | 1,517 | 366,246 |
| 3 | 30 | 60.99 | 100.00 | 99.99 | 100.00 | 43.25 | 95,985 | 47.70 | 16.11 | 1,517 | 366,246 |
| 3 | 45 | 44.00 | 100.00 | 99.99 | 100.00 | 33.23 | 120,372 | 34.41 | 9.22 | 0 | 366,246 |

### E5. Re-query interval × backoff

**Design.** `engine.RequeryIntervalMinutes` ∈ {5,10,20,30} × `engine.RequeryBackoff` ∈ {1,2}.

**Finding.** Re-querying too fast spends the budget before partners know the answer (5 min, no backoff: RSR 39 %). Spreading the same three queries out raises RSR to 82 % at 30 min, with slower resolution (MTRT 30–38 min). Wrong reversals do not follow the interval steadily: they depend on where query times fall against the transient-FAILED period. The confirmation window (E4) is the more reliable control.

Sweep #37, 8 runs in 48 s.

| engine.RequeryIntervalMinutes | engine.RequeryBackoff | RSR % | Recon P % | Recon R % | Recon F1 % | Exc. prec. % | Manual cases | PRMI % | MTRT min | Wrong rev. | TSQ calls |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| 5 | 1 | 38.62 | 100.00 | 99.99 | 100.00 | 31.23 | 128,087 | 30.21 | 4.27 | 0 | 370,045 |
| 5 | 2 | 58.96 | 100.00 | 99.99 | 100.00 | 43.81 | 98,904 | 46.11 | 9.70 | 3,332 | 370,181 |
| 10 | 1 | 60.41 | 100.00 | 99.99 | 100.00 | 44.07 | 96,820 | 47.25 | 12.21 | 2,674 | 366,488 |
| 10 | 2 | 71.34 | 100.00 | 99.99 | 100.00 | 51.73 | 81,132 | 55.79 | 18.77 | 1,977 | 366,246 |
| 20 | 1 | 76.06 | 100.00 | 99.99 | 100.00 | 57.83 | 74,360 | 59.48 | 20.30 | 3,010 | 332,771 |
| 20 | 2 | 77.74 | 100.00 | 99.99 | 100.00 | 59.44 | 71,945 | 60.80 | 25.45 | 2,766 | 332,870 |
| 30 | 1 | 80.18 | 100.00 | 99.99 | 100.00 | 61.07 | 68,449 | 62.70 | 29.76 | 1,806 | 330,415 |
| 30 | 2 | 81.50 | 100.00 | 99.99 | 100.00 | 62.76 | 66,551 | 63.74 | 37.55 | 1,774 | 330,426 |

### E6. Reference normalisation

**Design.** `engine.NormaliseReferences` on vs off. 1.4 % of partner references (12,820) carry stray spaces, a leading apostrophe or lower case; the POS acquirer has the most (5 %).

**Finding.** Without normalisation, reconciliation precision drops from 100 % to 67.6 % (F1 80.6 %) and manual cases rise by 18,252: each noisy reference becomes a false 'missing' record plus a false orphan. Recovery (RSR) is unaffected because it uses the status query, not the file.

Sweep #38, 2 runs in 12 s.

| engine.NormaliseReferences | RSR % | Recon P % | Recon R % | Recon F1 % | Exc. prec. % | Manual cases | PRMI % | MTRT min | Wrong rev. | TSQ calls |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| True | 71.34 | 100.00 | 99.99 | 100.00 | 51.73 | 81,132 | 55.79 | 18.77 | 1,977 | 366,246 |
| False | 71.36 | 67.58 | 99.66 | 80.55 | 41.77 | 99,384 | 45.85 | 12.13 | 1,977 | 386,714 |

### E7. Idempotency under duplicate work

**Design.** `runtime.DuplicateTickRate` ∈ {0,0.1,0.3,0.6} × `runtime.LostAckRate` ∈ {0,0.2,0.5}.

**Finding.** No transaction was reversed more than once in any of the 12 runs. Duplicate ticks change nothing, because the second pass finds the transaction already closed. Lost acknowledgements are absorbed by the ledger's idempotency key: 8,171 duplicate postings blocked at 20 % and 20,577 at 50 %, none applied (Section 2.2.6).

Sweep #39, 12 runs in 75 s.

| runtime.DuplicateTickRate | runtime.LostAckRate | RSR % | Recon P % | Recon R % | Recon F1 % | Exc. prec. % | Manual cases | PRMI % | MTRT min | Wrong rev. | TSQ calls | Dup. reversals blocked | Max reversals/tx |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| 0 | 0 | 71.34 | 100.00 | 99.99 | 100.00 | 51.73 | 81,132 | 55.79 | 18.77 | 1,977 | 366,246 | 0 | 1 |
| 0 | 0.2 | 71.34 | 100.00 | 99.99 | 100.00 | 51.73 | 81,132 | 55.79 | 18.77 | 1,977 | 366,246 | 8,171 | 1 |
| 0 | 0.5 | 71.34 | 100.00 | 99.99 | 100.00 | 51.73 | 81,132 | 55.79 | 18.77 | 1,977 | 366,246 | 20,577 | 1 |
| 0.1 | 0 | 71.34 | 100.00 | 99.99 | 100.00 | 51.73 | 81,132 | 55.79 | 18.77 | 1,977 | 366,246 | 0 | 1 |
| 0.1 | 0.2 | 71.34 | 100.00 | 99.99 | 100.00 | 51.73 | 81,132 | 55.79 | 18.77 | 1,977 | 366,246 | 8,171 | 1 |
| 0.1 | 0.5 | 71.34 | 100.00 | 99.99 | 100.00 | 51.73 | 81,132 | 55.79 | 18.77 | 1,977 | 366,246 | 20,577 | 1 |
| 0.3 | 0 | 71.34 | 100.00 | 99.99 | 100.00 | 51.73 | 81,132 | 55.79 | 18.77 | 1,977 | 366,246 | 0 | 1 |
| 0.3 | 0.2 | 71.34 | 100.00 | 99.99 | 100.00 | 51.73 | 81,132 | 55.79 | 18.77 | 1,977 | 366,246 | 8,171 | 1 |
| 0.3 | 0.5 | 71.34 | 100.00 | 99.99 | 100.00 | 51.73 | 81,132 | 55.79 | 18.77 | 1,977 | 366,246 | 20,577 | 1 |
| 0.6 | 0 | 71.34 | 100.00 | 99.99 | 100.00 | 51.73 | 81,132 | 55.79 | 18.77 | 1,977 | 366,246 | 0 | 1 |
| 0.6 | 0.2 | 71.34 | 100.00 | 99.99 | 100.00 | 51.73 | 81,132 | 55.79 | 18.77 | 1,977 | 366,246 | 8,171 | 1 |
| 0.6 | 0.5 | 71.34 | 100.00 | 99.99 | 100.00 | 51.73 | 81,132 | 55.79 | 18.77 | 1,977 | 366,246 | 20,577 | 1 |

### E8. Escalation time limit × re-query budget

**Design.** `engine.EscalateAfterMinutes` ∈ {60,240,720,1440} × `engine.MaxRequeries` ∈ {3,8}.

**Finding.** With 3 re-queries every unresolved item has used its budget within about 75 minutes, so the limit only changes how soon the same items escalate. With 8 re-queries the limit decides how long recovery may keep trying: 60 min gives 71 % RSR, 1,440 min gives 97 % and leaves 1,696 recoverable items for people instead of 39,159. This is the 'long tail' Bailis and Ghodsi (2013) describe.

Sweep #40, 8 runs in 60 s.

| engine.EscalateAfterMinutes | engine.MaxRequeries | RSR % | Recon P % | Recon R % | Recon F1 % | Exc. prec. % | Manual cases | PRMI % | MTRT min | Wrong rev. | TSQ calls | Recoverable escalated | Time to escalate min |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| 60 | 3 | 71.34 | 100.00 | 99.99 | 100.00 | 51.73 | 81,132 | 55.79 | 18.77 | 1,977 | 366,246 | 39,159 | 60.00 |
| 60 | 8 | 71.34 | 100.00 | 99.99 | 100.00 | 51.73 | 81,132 | 55.79 | 18.77 | 1,977 | 366,246 | 39,159 | 60.00 |
| 240 | 3 | 71.34 | 100.00 | 99.99 | 100.00 | 51.73 | 81,132 | 55.79 | 18.77 | 1,977 | 366,246 | 39,159 | 74.81 |
| 240 | 8 | 89.60 | 100.00 | 99.99 | 100.00 | 76.42 | 54,917 | 70.08 | 36.17 | 1,972 | 448,560 | 12,949 | 240.00 |
| 720 | 3 | 71.34 | 100.00 | 99.99 | 100.00 | 51.73 | 81,132 | 55.79 | 18.77 | 1,977 | 366,246 | 39,159 | 74.81 |
| 720 | 8 | 95.91 | 100.00 | 99.99 | 100.00 | 91.55 | 45,860 | 75.01 | 62.54 | 1,987 | 489,070 | 3,877 | 720.00 |
| 1440 | 3 | 71.34 | 100.00 | 99.99 | 100.00 | 51.73 | 81,132 | 55.79 | 18.77 | 1,977 | 366,246 | 39,159 | 74.81 |
| 1440 | 8 | 97.43 | 100.00 | 99.99 | 100.00 | 96.12 | 43,689 | 76.19 | 81.27 | 1,997 | 502,973 | 1,696 | 1440.00 |

### E9. Tuned settings under gateway stress

**Design.** Re-query budget 5 and confirmation window 45 min, at timeout rates 0.1, 0.3 and 0.5.

**Finding.** At the normal 10 % timeout rate the tuned settings reach RSR 90.0 % with 62 wrong reversals (all at the slow POS acquirer), against 71.3 % and 1,977 for the defaults. Under heavier timeouts RSR falls (59 % at 50 %), but wrong reversals fall to zero because fewer FAILED answers get through.

Sweep #41, 3 runs in 32 s.

| runtime.TimeoutRate | RSR % | Recon P % | Recon R % | Recon F1 % | Exc. prec. % | Manual cases | PRMI % | MTRT min | Wrong rev. | TSQ calls |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| 0.1 | 90.04 | 100.00 | 99.99 | 100.00 | 73.78 | 54,297 | 70.41 | 54.15 | 62 | 500,097 |
| 0.3 | 79.87 | 100.00 | 99.99 | 100.00 | 58.10 | 68,886 | 62.47 | 57.54 | 24 | 539,771 |
| 0.5 | 59.07 | 100.00 | 99.99 | 100.00 | 40.51 | 98,739 | 46.20 | 58.54 | 0 | 601,102 |

### E10. Fee-aware matching × amount tolerance

**Design.** `engine.FeeAwareMatching` on/off × `engine.AmountToleranceKobo` ∈ {0, 25, 50, 100, 1,000, 10,000} (100 kobo = ₦1). Three of the four gateways settle net of fees; two round their fee to the nearest naira.

**Finding.** Ignoring fees makes almost every card, POS and online-gateway record look wrong: precision 10.6 %, about 717,000 manual cases. Expecting gross minus the agreed fee but demanding an exact match still fails on the partners' naira rounding (precision 15.6 %). A tolerance of 50 kobo, which is the largest rounding error, gives 100 % precision and 100 % recall. Larger tolerances start hiding real discrepancies: recall 99.6 % at ₦10 and 96.2 % at ₦100. The ₦1 tolerance (100 kobo) used in the reference configuration is in the safe range. With tolerance 0, RSR also drops, because correctly recovered transactions are then falsely flagged and need a person anyway.

Sweep #42, 12 runs in 79 s.

| engine.AmountToleranceKobo | engine.FeeAwareMatching | RSR % | Recon P % | Recon R % | Recon F1 % | Exc. prec. % | Manual cases | PRMI % | MTRT min | Wrong rev. | TSQ calls |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| 0 | True | 61.43 | 15.62 | 100.00 | 27.02 | 8.59 | 488,946 | -166.41 | 18.77 | 1,977 | 366,246 |
| 0 | False | 53.74 | 10.61 | 100.00 | 19.19 | 5.85 | 717,126 | -290.74 | 18.77 | 1,977 | 366,246 |
| 25 | True | 66.41 | 26.93 | 100.00 | 42.44 | 14.68 | 285,966 | -55.82 | 18.77 | 1,977 | 366,246 |
| 25 | False | 53.74 | 10.61 | 99.99 | 19.19 | 5.85 | 717,118 | -290.74 | 18.77 | 1,977 | 366,246 |
| 50 | True | 71.34 | 100.00 | 100.00 | 100.00 | 51.74 | 81,136 | 55.79 | 18.77 | 1,977 | 366,246 |
| 50 | False | 53.74 | 10.61 | 99.99 | 19.19 | 5.85 | 717,115 | -290.74 | 18.77 | 1,977 | 366,246 |
| 100 | True | 71.34 | 100.00 | 99.99 | 100.00 | 51.73 | 81,132 | 55.79 | 18.77 | 1,977 | 366,246 |
| 100 | False | 53.75 | 10.61 | 99.97 | 19.19 | 5.85 | 716,942 | -290.64 | 18.77 | 1,977 | 366,246 |
| 1000 | True | 71.34 | 100.00 | 99.60 | 99.80 | 51.56 | 80,837 | 55.95 | 18.77 | 1,977 | 366,246 |
| 1000 | False | 54.10 | 10.85 | 99.71 | 19.57 | 5.97 | 699,552 | -281.17 | 18.77 | 1,977 | 366,246 |
| 10000 | True | 71.34 | 100.00 | 96.21 | 98.07 | 49.97 | 78,272 | 57.35 | 18.77 | 1,977 | 366,246 |
| 10000 | False | 58.51 | 14.54 | 96.93 | 25.28 | 7.79 | 509,125 | -177.41 | 18.77 | 1,977 | 366,246 |

## 6. User acceptance test (to be carried out)

The Technology Acceptance Model (§2.3.2) needs real users and cannot be simulated. Suggested procedure:

1. Recruit 5–10 people who handle payment operations or finance (or classmates if none are available; say so).
2. Give each person the same tasks on a stored run: find a transaction's audit trail, filter the exception queue
   to High-priority mismatches, resolve one case, compare two runs, and generate a small dataset.
3. Record task completion and time taken, then give the Appendix E questionnaire (perceived usefulness and perceived ease of use, 5-point scale).
4. Report the mean and spread per item and per construct, and quote the main comments. This fills the "use and user satisfaction" row of Table 2.2.

## 7. Functional and robustness tests

All were executed against the running system during development.

| # | Test | Expected | Result |
|---|---|---|---|
| F1 | Generate the 1,000,000-record multi-gateway dataset through the API | 1,915,000 rows in MySQL, status *ready* | Pass: 92 s (LOAD DATA). A 1M plain dataset took 48–65 s with the INSERT fallback |
| F2 | Replay the original configuration with seeds 1–3 on 1,000 records | Identical to the earlier Chapter Four (RSR 74.62 / 72.31 / 72.31 %) | Pass: identical |
| F3 | Store a 1M-record run's outcomes, exceptions, actions and audit trail | Browsable in the UI | Pass: 26 s (6 s load, 8 s simulate, 10 s store) |
| F4 | Filtered transaction query on 1M rows | Under 1 s | Pass: 0.5–0.6 s |
| F5 | Transaction detail: partner records, actions with `REV:<key>`, audit timeline | Complete trail | Pass |
| F6 | Resolve exception with a valid / an invalid resolution code | 204 / 400 with message | Pass |
| F7 | Rule with an unknown fact; settings with MaxRequeries = −1; gateway with fee > 50 % | 400, rejected | Pass |
| F8 | No token, tampered token, wrong password | 401 | Pass |
| F9 | Viewer starts a run | 403 | Pass |
| F10 | MySQL `local_infile` disabled | Automatic fallback to batched INSERT | Pass |
| F11 | API stopped while generating 500,000 records, then started | Prompt shutdown; dataset and job marked *failed*; runs on it refused | Pass after fix (shutdown 1.1 s). The first attempt found jobs ignored the shutdown signal |
| F12 | Next.js production build; all pages load against the API | No errors | Pass |
| F13 | Baseline rule sets (none; no reversal) selectable for a single run | Run uses only the chosen rules | Pass (E0) |
| F14 | Per-gateway results and priority precision on every run page | Shown and consistent with totals | Pass. Gateway counts add up to the overall totals |

## 8. How to reproduce

```bash
# API and MySQL running (see README.md)
node tools/run-test-plan.mjs --password "<admin password>"                 # full plan, 1M records, ~15 min
node tools/run-test-plan.mjs --volume 100000 --password "<…>"              # faster rehearsal
node tools/run-test-plan.mjs --only E0,E10 --password "<…>"                # selected experiments
```

The runner reuses the dataset if one with the same profile, volume and seed exists. Results are written to
`test-results/summary.md` and `results.json`. In the UI: Runs & sweeps → choose the dataset → pick a rule set,
engine parameters and runtime conditions → *Start run*, or a *Parameter sweep* preset.

## 9. Limitations

* The data is synthetic, modelled on the behaviour described in Chapter Two; real bank and switch data is
  confidential. Fees, delays and failure shares are modelling assumptions and should be calibrated against real
  partner agreements and logs where possible.
* Real settlement files contain cases not generated here (partial reversals, chargebacks, one-to-many settlement
  lines), so reconciliation scores on real data would be lower than the 100 % reached here.
* The mock gateway models timeouts, delays and transient failures statistically rather than reproducing any
  partner's actual status-code set.
* Timings depend on hardware and MySQL configuration.
