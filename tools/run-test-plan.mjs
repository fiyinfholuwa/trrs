#!/usr/bin/env node
// TRRS test-plan runner. Generates ONE dataset (default: 1,000,000 records, profile multi_gateway: four payment
// gateways with different fees, settlement timing, reference quality, timeouts and speed) and replays it under
// many configurations through the API. Writes test-results/results.json and test-results/summary.md.
//
//   E0      baselines from Section 2.2.10 (manual, scripts, reconciliation software) vs TRRS default and tuned
//   E1-E10  parameter experiments on the same dataset; results by gateway and exception-queue quality
//
// Usage:  node tools/run-test-plan.mjs [--api http://localhost:5080] [--user admin] [--password ...]
//                                      [--volume 1000000] [--profile multi_gateway] [--only E0,E2]
// Needs Node 18+. A dataset with the same profile, volume and seed is reused if it already exists.

import { mkdirSync, writeFileSync } from "node:fs";

const arg = (name, def) => { const i = process.argv.indexOf(`--${name}`); return i > 0 ? process.argv[i + 1] : def; };
const API = arg("api", process.env.TRRS_API ?? "http://localhost:5080");
const USER = arg("user", process.env.TRRS_USER ?? "admin");
const PASSWORD = arg("password", process.env.TRRS_PASSWORD ?? "Admin@12345");
const VOLUME = Number(arg("volume", "1000000"));
const PROFILE = arg("profile", "multi_gateway");
const ONLY = (arg("only", "") ?? "").split(",").filter(Boolean);
const SEED = 7;
const want = (code) => !ONLY.length || ONLY.includes(code);

let token = "";
async function call(method, path, body) {
  const res = await fetch(API + path, {
    method, headers: { "Content-Type": "application/json", ...(token ? { Authorization: `Bearer ${token}` } : {}) },
    body: body === undefined ? undefined : JSON.stringify(body),
  });
  const text = await res.text();
  const data = text ? JSON.parse(text) : undefined;
  if (!res.ok) throw new Error(`${method} ${path} -> ${res.status}: ${data?.error ?? text}`);
  return data;
}
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
async function waitJob(id, label) {
  for (;;) {
    const j = await call("GET", `/api/jobs/${id}`);
    if (j.status === "done" || j.status === "failed") {
      if (j.status === "failed") throw new Error(`${label} failed: ${j.message}`);
      console.log(`  ${label}: done. ${j.message ?? ""}`);
      return j;
    }
    await sleep(2000);
  }
}

const results = [], timings = [], extra = {};
const t00 = Date.now();
token = (await call("POST", "/api/auth/login", { username: USER, password: PASSWORD })).token;
console.log(`Signed in to ${API}. Profile ${PROFILE}, ${VOLUME.toLocaleString("en-GB")} records.`);

// ---- The one dataset ----
console.log("\nDataset (generated once, reused by every experiment)");
let id;
{
  const hit = (await call("GET", "/api/datasets")).find((d) => d.profileName === PROFILE && d.volume === VOLUME && d.seed === SEED && d.status === "ready");
  if (hit) { id = hit.id; console.log(`  reuse dataset #${id} ${hit.name}`); }
  else {
    const t0 = Date.now();
    const r = await call("POST", "/api/datasets", { profile: PROFILE, volume: VOLUME, seed: SEED, name: `${PROFILE} ${VOLUME.toLocaleString("en-GB")} (test plan)` });
    await waitJob(r.jobId, `generate ${PROFILE}`);
    timings.push({ step: "generate dataset", seconds: (Date.now() - t0) / 1000 });
    id = r.datasetId;
  }
}
const dataset = await call("GET", `/api/datasets/${id}`);
const stored = await call("GET", "/api/settings");
const storedRules = (await call("GET", "/api/rules")).map((r) => ({ code: r.code, name: r.name, priority: r.priority, conditions: r.conditions, action: r.action, isActive: r.isActive }));

// Reference configuration: the stored defaults plus a ₦1 amount tolerance for fee rounding (justified by E10).
const REF = { ...stored, feeAwareMatching: true, amountToleranceKobo: 100 };
const TUNED = { ...REF, maxRequeries: 5, failedConfirmWindowMinutes: 45 };
const EXACT = { ...REF, normaliseReferences: false, feeAwareMatching: false, amountToleranceKobo: 0 };

async function sweep(code, title, body) {
  if (!want(code)) return;
  console.log(`\n${code}: ${title}`);
  const t0 = Date.now();
  const r = await call("POST", "/api/sweeps", { name: `${code} ${title}`, datasetId: id, engine: REF, ...body });
  await waitJob(r.jobId, `${code} (${r.runIds.length} runs)`);
  const s = await call("GET", `/api/sweeps/${r.sweepId}`);
  const seconds = (Date.now() - t0) / 1000;
  timings.push({ step: `${code} ${r.runIds.length} runs`, seconds });
  results.push({ code, title, sweepId: r.sweepId, parameter: body.parameter, parameter2: body.parameter2 ?? null, repeats: body.repeats ?? 1, seconds, points: s.points });
}

async function run(label, engine, rules) {
  const r = await call("POST", "/api/runs", { datasetId: id, label, engine, rules, persistOutcome: false });
  await waitJob(r.jobId, label);
  return call("GET", `/api/runs/${r.runId}`);
}

// ---- E0: baselines (Section 2.2.10) ----
if (want("E0")) {
  console.log("\nE0: Current practice baselines vs TRRS");
  const t0 = Date.now();
  const runs = [
    ["B1", "Fully manual (no automation, exact spreadsheet matching)", EXACT, []],
    ["B2", "Scripts: status queries and auto-confirm, reversals manual, exact matching", EXACT, storedRules.filter((r) => r.action !== "REVERSE")],
    ["B3", "Reconciliation software: cleaned, fee-aware matching, no recovery", REF, []],
    ["B4", "TRRS, default settings", REF, undefined],
    ["B5", "TRRS, tuned (5 re-queries, 45-min window)", TUNED, undefined],
  ];
  extra.baselines = [];
  for (const [code, label, engine, rules] of runs) {
    const r = await run(`E0 ${code} ${label}`, engine, rules);
    extra.baselines.push({ code, label, runId: r.id, metrics: r.metrics, row: r });
  }
  timings.push({ step: "E0 5 runs", seconds: (Date.now() - t0) / 1000 });
}

await sweep("E1", "Repeatability: five runtime seeds", { parameter: "runtime.Seed", values: [1, 2, 3, 4, 5] });
await sweep("E2", "Re-query budget x gateway timeout rate",
  { parameter: "engine.MaxRequeries", values: [1, 2, 3, 4, 5, 6, 8], parameter2: "runtime.TimeoutRate", values2: [0.05, 0.1, 0.2, 0.4] });
await sweep("E3", "Partner slowness x re-query budget",
  { parameter: "runtime.PartnerDelayFactor", values: [0.5, 1, 2, 4, 8], parameter2: "engine.MaxRequeries", values2: [3, 5] });
await sweep("E4", "Reversal guard: FAILED confirmations x confirmation window",
  { parameter: "engine.FailedConfirmations", values: [1, 2, 3], parameter2: "engine.FailedConfirmWindowMinutes", values2: [0, 15, 30, 45] });
await sweep("E5", "Re-query interval x backoff",
  { parameter: "engine.RequeryIntervalMinutes", values: [5, 10, 20, 30], parameter2: "engine.RequeryBackoff", values2: [1, 2] });
await sweep("E6", "Reference normalisation on/off", { parameter: "engine.NormaliseReferences", values: [true, false] });
await sweep("E7", "Idempotency stress: duplicate scheduler ticks x lost acknowledgements",
  { parameter: "runtime.DuplicateTickRate", values: [0, 0.1, 0.3, 0.6], parameter2: "runtime.LostAckRate", values2: [0, 0.2, 0.5] });
await sweep("E8", "Escalation time limit (R4) x re-query budget",
  { parameter: "engine.EscalateAfterMinutes", values: [60, 240, 720, 1440], parameter2: "engine.MaxRequeries", values2: [3, 8] });
await sweep("E9", "Tuned settings (5 re-queries, 45-min window) under gateway stress",
  { parameter: "runtime.TimeoutRate", values: [0.1, 0.3, 0.5], engine: TUNED });
await sweep("E10", "Fee-aware matching x amount tolerance",
  { parameter: "engine.AmountToleranceKobo", values: [0, 25, 50, 100, 1000, 10000], parameter2: "engine.FeeAwareMatching", values2: [true, false] });

// ---- Write results ----
mkdirSync("test-results", { recursive: true });
writeFileSync("test-results/results.json", JSON.stringify({ api: API, volume: VOLUME, seed: SEED, profile: PROFILE, datasetId: id, dataset, reference: REF, tuned: TUNED, timings, extra, results }, null, 2));

const INT = ["wrongReversals", "exceptionsRaised", "statusQueries", "duplicatesBlocked", "maxReversalEffects", "eligibleEscalated", "manualCases", "resolvedAutomatically"];
const f = (k, v, sd) => v == null ? "–" : (INT.includes(k) ? Math.round(v).toLocaleString("en-GB") : Number(v).toFixed(2)) + (sd ? ` ± ${INT.includes(k) ? Math.round(sd) : Number(sd).toFixed(2)}` : "");
const M = [["rsr", "RSR %"], ["reconPrecision", "Recon P %"], ["reconRecall", "Recon R %"], ["reconF1", "Recon F1 %"], ["exceptionPrecision", "Exc. prec. %"],
  ["manualCases", "Manual cases"], ["prmi", "PRMI %"], ["mtrtMinutes", "MTRT min"], ["wrongReversals", "Wrong rev."], ["statusQueries", "TSQ calls"]];
const SPECIAL = { E1: [], E7: [["duplicatesBlocked", "Dup. reversals blocked"], ["maxReversalEffects", "Max reversals/tx"]],
  E8: [["eligibleEscalated", "Recoverable escalated"], ["meanTimeToEscalate", "Time to escalate min"]] };

let md = `# TRRS test-plan results\n\nOne dataset: profile ${PROFILE}, ${VOLUME.toLocaleString("en-GB")} records, data seed ${SEED} (dataset #${id}). ` +
  `Reference configuration = stored defaults + fee-aware matching with a 100-kobo (₦1) tolerance. Total time ${(((Date.now() - t00) / 60000)).toFixed(1)} min.\n`;

if (extra.baselines) {
  md += `\n## E0: Current practice baselines vs TRRS\n\n| Code | Approach | RSR % | Recon P % | Recon R % | Recon F1 % | Resolved automatically | Exceptions | Unresolved, no exception | Manual cases | PRMI % | MTRT min | Wrong rev. | TSQ calls |\n|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|\n`;
  for (const b of extra.baselines) {
    const m = b.metrics;
    md += `| ${b.code} | ${b.label} | ${f("rsr", m.rsr)} | ${f("p", m.reconPrecision)} | ${f("r", m.reconRecall)} | ${f("f", m.reconF1)} | ${f("resolvedAutomatically", m.resolvedAutomatically)} | ${f("exceptionsRaised", m.exceptionsRaised)} | ${f("manualCases", m.unresolvedAtEnd)} | ${f("manualCases", m.manualCases)} | ${f("prmi", m.prmi)} | ${m.resolvedAutomatically ? f("m", m.mtrtMinutes) : "–"} | ${f("wrongReversals", m.wrongReversals)} | ${f("statusQueries", m.statusQueries)} |\n`;
  }
  for (const code of ["B4", "B5"]) {
    const b = extra.baselines.find((x) => x.code === code);
    md += `\n### Results by gateway: ${code} ${b.label}\n\n| Gateway | Transactions | Recoverable | RSR % | Recon P % | Recon R % | Recon F1 % | Exceptions | Exc. prec. % | Manual cases | PRMI % | MTRT min | Wrong rev. | TSQ calls | Timeouts |\n|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|\n`;
    for (const g of b.metrics.byGateway)
      md += `| ${g.gateway} | ${f("manualCases", g.transactions)} | ${f("manualCases", g.eligible)} | ${f("x", g.rsr)} | ${f("x", g.reconPrecision)} | ${f("x", g.reconRecall)} | ${f("x", g.reconF1)} | ${f("manualCases", g.exceptionsRaised)} | ${f("x", g.exceptionPrecision)} | ${f("manualCases", g.manualCases)} | ${f("x", g.prmi)} | ${f("x", g.mtrtMinutes)} | ${f("manualCases", g.wrongReversals)} | ${f("manualCases", g.statusQueries)} | ${f("manualCases", g.queryTimeouts)} |\n`;
  }
  md += `\n### Exception-queue quality (priority triage)\n\n| Run | Group | Cases | Genuinely needed a person % |\n|---|---|---:|---:|\n`;
  for (const code of ["B4", "B5"]) {
    const m = extra.baselines.find((x) => x.code === code).metrics;
    for (const [k, v] of Object.entries(m.exceptionsByPriority)) md += `| ${code} | Priority ${k} | ${f("manualCases", v)} | ${f("x", m.exceptionPrecisionByPriority[k])} |\n`;
    for (const [k, v] of Object.entries(m.exceptionsByType)) md += `| ${code} | ${k} | ${f("manualCases", v)} | ${f("x", m.exceptionPrecisionByType[k])} |\n`;
    md += `| ${code} | Share of genuinely needed cases marked High | | ${f("x", m.justifiedShareInHigh)} |\n`;
  }
}
for (const r of results) {
  const cols = [...M, ...(SPECIAL[r.code] ?? [])];
  md += `\n## ${r.code}: ${r.title}\n\nSweep #${r.sweepId}, ${r.points.reduce((a, p) => a + p.n, 0)} runs in ${r.seconds.toFixed(0)} s.\n\n`;
  md += `| ${r.parameter} |${r.parameter2 ? ` ${r.parameter2} |` : ""} ${cols.map((m) => m[1]).join(" | ")} |\n|---|${r.parameter2 ? "---|" : ""}${cols.map(() => "---:").join("|")}|\n`;
  for (const p of r.points)
    md += `| ${p.value} |${r.parameter2 ? ` ${p.value2} |` : ""} ${cols.map(([k]) => f(k, p[k], r.repeats > 1 ? p[k + "Sd"] : 0)).join(" | ")} |\n`;
}
md += `\n## Timings\n\n| Step | Seconds |\n|---|---:|\n${timings.map((t) => `| ${t.step} | ${t.seconds.toFixed(0)} |`).join("\n")}\n`;
writeFileSync("test-results/summary.md", md);
console.log(`\nWrote test-results/results.json and test-results/summary.md (${((Date.now() - t00) / 60000).toFixed(1)} min)`);
