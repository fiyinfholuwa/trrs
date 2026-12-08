"use client";
import Link from "next/link";
import { useRouter } from "next/navigation";
import { useEffect, useState } from "react";
import { api, canRun, Dataset, EngineSettings, Run, RuntimeConditions } from "@/lib/api";
import { fmtDate, fmtInt, fmtMetric, fmtMs, parseValues } from "@/lib/format";
import { Badge, ErrorBox, HelpTip, JobProgress, Modal, NumField, PageHead, useApi, useQueryParam, SkeletonRows } from "@/components/ui";
import { EngineForm, RuntimeForm } from "@/components/forms";
import { useUser } from "@/components/Shell";
import { IconCompare, IconPlay } from "@/components/icons";

const PRESETS = [
  { name: "Re-query budget", p: "engine.MaxRequeries", v: "1, 2, 3, 4, 5, 8", p2: "", v2: "" },
  { name: "Budget × timeouts", p: "engine.MaxRequeries", v: "1, 3, 5, 8", p2: "runtime.TimeoutRate", v2: "0.05, 0.2, 0.4" },
  { name: "Reversal guard", p: "engine.FailedConfirmations", v: "1, 2, 3", p2: "engine.FailedConfirmWindowMinutes", v2: "0, 15, 30" },
  { name: "Partner slowness", p: "runtime.PartnerDelayFactor", v: "0.5, 1, 2, 4, 8", p2: "engine.MaxRequeries", v2: "3, 5" },
  { name: "Idempotency stress", p: "runtime.DuplicateTickRate", v: "0, 0.1, 0.3, 0.6", p2: "runtime.LostAckRate", v2: "0, 0.2, 0.5" },
  { name: "Fee tolerance", p: "engine.AmountToleranceKobo", v: "0, 25, 50, 100, 1000, 10000", p2: "engine.FeeAwareMatching", v2: "true, false" },
  { name: "Gateway timeouts", p: "runtime.TimeoutRate", v: "0, 0.1, 0.2, 0.3, 0.4, 0.5, 0.6", p2: "", v2: "" },
  { name: "Normalisation on/off", p: "engine.NormaliseReferences", v: "true, false", p2: "", v2: "" },
  { name: "Re-query interval", p: "engine.RequeryIntervalMinutes", v: "5, 10, 20, 30", p2: "engine.RequeryBackoff", v2: "1, 2" },
  { name: "Seed variance", p: "runtime.Seed", v: "1, 2, 3, 4, 5", p2: "", v2: "" },
];

export default function Experiments() {
  const user = useUser();
  const router = useRouter();
  const [qDataset, qReady] = useQueryParam("datasetId");
  const { data: datasets } = useApi<Dataset[]>("/datasets");
  const { data: meta } = useApi<any>("/meta");
  const { data: runs, reload } = useApi<Run[]>("/runs?limit=200");
  const { data: sweeps, reload: reloadSweeps } = useApi<any[]>("/sweeps");
  const ready = datasets?.filter((d) => d.status === "ready") ?? [];

  const [mode, setMode] = useState<"run" | "sweep">("run");
  const [open, setOpen] = useState(false);
  const [datasetId, setDatasetId] = useState<number | null>(null);
  const [engine, setEngine] = useState<EngineSettings | null>(null);
  const [runtime, setRuntime] = useState<RuntimeConditions | null>(null);
  const [label, setLabel] = useState("");
  const [persist, setPersist] = useState(true);
  const [ruleSet, setRuleSet] = useState<"stored" | "none" | "scripts">("stored");
  const { data: storedRules } = useApi<any[]>("/rules");
  const [p1, setP1] = useState("engine.MaxRequeries"); const [v1, setV1] = useState("1, 2, 3, 5, 8");
  const [p2, setP2] = useState(""); const [v2, setV2] = useState("");
  const [repeats, setRepeats] = useState(1);
  const [sweepDatasets, setSweepDatasets] = useState<number[]>([]);
  const [jobs, setJobs] = useState<{ id: string; link: string }[]>([]);
  const [err, setErr] = useState<string | null>(null);
  const [selected, setSelected] = useState<number[]>([]);

  useEffect(() => { api<EngineSettings>("/settings").then(setEngine).catch((e) => setErr(e.message)); }, []);
  useEffect(() => {
    if (!qReady || !datasets || datasetId) return;
    const first = qDataset ? Number(qDataset) : ready[0]?.id;
    if (first) setDatasetId(first);
    if (qDataset && canRun(user)) { setMode("run"); setOpen(true); }
  }, [qReady, datasets]); // eslint-disable-line react-hooks/exhaustive-deps
  useEffect(() => {
    if (!datasetId) return;
    api<any>(`/datasets/${datasetId}`).then((d) => setRuntime(d.runtimeJson)).catch((e) => setErr(e.message));
  }, [datasetId]);

  async function start() {
    setErr(null);
    try {
      if (mode === "run") {
        // Baselines from Section 2.2.10: no automation, or status-query scripts that never reverse.
        const rules = ruleSet === "stored" ? undefined
          : ruleSet === "none" ? []
          : (storedRules ?? []).filter((r) => r.action !== "REVERSE").map((r) => ({ code: r.code, name: r.name, priority: r.priority, conditions: r.conditions, action: r.action, isActive: r.isActive }));
        const r = await api<{ runId: number; jobId: string }>("/runs", { method: "POST", body: { datasetId, label: label || undefined, engine, runtime, rules, persistOutcome: persist } });
        setJobs((j) => [{ id: r.jobId, link: `/runs/${r.runId}` }, ...j]); setOpen(false);
      } else {
        const byDataset = p1 === "dataset";
        const body: any = {
          name: label || undefined, datasetId: byDataset ? null : datasetId, parameter: p1,
          values: byDataset ? sweepDatasets : parseValues(v1), repeats, engine, persistOutcome: persist,
          runtime: byDataset ? undefined : runtime,
        };
        if (p2) { body.parameter2 = p2; body.values2 = parseValues(v2); }
        const r = await api<{ sweepId: number; jobId: string }>("/sweeps", { method: "POST", body });
        setJobs((j) => [{ id: r.jobId, link: `/sweeps/${r.sweepId}` }, ...j]); setOpen(false);
      }
      reload(); reloadSweeps();
    } catch (e: any) { setErr(e.message); }
  }

  const count = p1 === "dataset" ? sweepDatasets.length * repeats : parseValues(v1).length * (p2 ? Math.max(1, parseValues(v2).length) : 1) * repeats;
  const vol = ready.find((d) => d.id === datasetId)?.txCount ?? 0;

  return (
    <>
      <PageHead title="Runs & sweeps" sub="Replay a stored dataset through the rule engine. A run uses one configuration; a sweep repeats it across a range of parameter values.">
        {canRun(user) && <>
          <button onClick={() => { setMode("sweep"); setPersist(false); setOpen(true); }}><IconCompare />New sweep</button>
          <button className="primary" onClick={() => { setMode("run"); setPersist(true); setOpen(true); }}><IconPlay />New run</button>
        </>}
      </PageHead>
      {!open && <ErrorBox error={err} />}
      {jobs.length > 0 && (
        <div className="card white">
          <div className="card-head"><h2>In progress</h2><button className="small ghost" onClick={() => setJobs([])}>Clear</button></div>
          {jobs.map((j) => (
            <div key={j.id}><JobProgress jobId={j.id} onDone={() => { reload(); reloadSweeps(); }} /><Link className="small" href={j.link}>Open results →</Link></div>
          ))}
        </div>
      )}
      {open && canRun(user) && (
        <Modal size="xl" title={mode === "run" ? "New run" : "New parameter sweep"} onClose={() => setOpen(false)}
          sub={mode === "run" ? "Replay one dataset with one set of engine parameters and runtime conditions." : "Run the same dataset many times, changing one or two parameters each time."}
          footer={ready.length === 0 ? undefined : <>
            <label className="note" style={{ display: "flex", alignItems: "center" }}>
              <input type="checkbox" checked={persist} onChange={(e) => setPersist(e.target.checked)} />Store outcomes
              <HelpTip>Saves per-transaction results, the exception queue and the audit trail so you can browse them. Slower; leave off for big sweeps.</HelpTip>
            </label>
            <button onClick={() => setOpen(false)}>Cancel</button>
            <button className="primary" onClick={start} disabled={!engine || (mode === "sweep" && count === 0)}>
              {mode === "run" ? "Start run" : `Start sweep (${count} runs)`}
            </button>
          </>}>
          <div className="tabs" role="tablist">
            <button role="tab" aria-selected={mode === "run"} className={mode === "run" ? "on" : ""} onClick={() => setMode("run")}>Single run</button>
            <button role="tab" aria-selected={mode === "sweep"} className={mode === "sweep" ? "on" : ""} onClick={() => { setMode("sweep"); setPersist(false); }}>Parameter sweep</button>
          </div>
          <ErrorBox error={err} />
          {ready.length === 0 ? <p className="muted">There is no ready dataset yet. Create one on the <Link href="/datasets">Datasets</Link> page first.</p> : (
            <>
              <div className="form-grid">
                {!(mode === "sweep" && p1 === "dataset") && (
                  <label className="field"><span>Dataset</span>
                    <select value={datasetId ?? ""} onChange={(e) => setDatasetId(Number(e.target.value))}>
                      {ready.map((d) => <option key={d.id} value={d.id}>#{d.id} {d.name} ({fmtInt(d.txCount)} tx)</option>)}
                    </select>
                  </label>
                )}
                <label className="field"><span>{mode === "run" ? "Label" : "Sweep name"} (optional)</span><input value={label} onChange={(e) => setLabel(e.target.value)} /></label>
                {mode === "run" && (
                  <label className="field"><span>Rule set</span>
                    <select value={ruleSet} onChange={(e) => setRuleSet(e.target.value as any)}>
                      <option value="stored">Stored rules (TRRS)</option>
                      <option value="scripts">Baseline: status queries only, no automatic reversal</option>
                      <option value="none">Baseline: no automation (fully manual)</option>
                    </select>
                    <small>Baselines follow the current practices in Section 2.2.10</small>
                  </label>
                )}
              </div>
              {mode === "sweep" && (
                <fieldset>
                  <legend>Sweep</legend>
                  <div className="row small" style={{ marginBottom: 8 }}>
                    <span className="muted">Presets:</span>
                    {PRESETS.map((p) => <button key={p.name} className="small" onClick={() => { setP1(p.p); setV1(p.v); setP2(p.p2); setV2(p.v2); }}>{p.name}</button>)}
                    <button className="small" onClick={() => { setP1("dataset"); setP2(""); }}>Compare profiles</button>
                  </div>
                  <div className="form-grid">
                    <label className="field"><span>Parameter</span>
                      <select value={p1} onChange={(e) => setP1(e.target.value)}>{meta?.sweepable.map((s: string) => <option key={s}>{s}</option>)}</select>
                    </label>
                    {p1 !== "dataset" ? (
                      <label className="field"><span>Values</span><input value={v1} onChange={(e) => setV1(e.target.value)} /><small>Comma separated</small></label>
                    ) : <div />}
                    <label className="field"><span>Second parameter (grid)</span>
                      <select value={p2} onChange={(e) => setP2(e.target.value)}>
                        <option value="">None</option>{meta?.sweepable.filter((s: string) => s !== "dataset" && s !== p1).map((s: string) => <option key={s}>{s}</option>)}
                      </select>
                    </label>
                    {p2 && <label className="field"><span>Second values</span><input value={v2} onChange={(e) => setV2(e.target.value)} /></label>}
                    <NumField label="Repeats per point" value={repeats} onChange={setRepeats} min={1} max={20} hint="Each repeat uses the next runtime seed" />
                  </div>
                  {p1 === "dataset" && (
                    <div style={{ marginBottom: 8 }}>
                      <div className="small muted" style={{ marginBottom: 4 }}>Datasets to compare (each uses its own profile’s runtime conditions):</div>
                      {ready.map((d) => (
                        <label key={d.id} className="small" style={{ display: "inline-block", marginRight: 14 }}>
                          <input type="checkbox" checked={sweepDatasets.includes(d.id)}
                            onChange={(e) => setSweepDatasets((s) => (e.target.checked ? [...s, d.id] : s.filter((x) => x !== d.id)))} />
                          #{d.id} {d.name}
                        </label>
                      ))}
                    </div>
                  )}
                  <p className="small muted">This creates <b>{count}</b> runs (limit 200). The swept parameter overrides the value set below.</p>
                </fieldset>
              )}
              {engine && <EngineForm value={engine} onChange={setEngine} />}
              {runtime && !(mode === "sweep" && p1 === "dataset") && <RuntimeForm value={runtime} onChange={setRuntime} />}
              {vol > 0 && <p className="muted small" style={{ margin: 0 }}>A 1M-record run takes roughly 10–30 s.</p>}
            </>
          )}
        </Modal>
      )}

      <div className="card tight white">
        <div className="card-head">
          <h2>Runs</h2>
          <button className="small primary" disabled={selected.length < 2} onClick={() => router.push(`/compare?ids=${selected.join(",")}`)}>Compare selected ({selected.length})</button>
        </div>
        <div className="table-wrap"><table>
          <thead><tr><th></th><th>#</th><th>Label</th><th>Dataset</th><th>Status</th><th className="num">RSR</th><th className="num">Recon F1</th><th className="num">Exc. precision</th><th className="num">PRMI</th><th className="num">MTRT</th><th className="num">Wrong rev.</th><th className="num">Sim time</th><th>Finished</th></tr></thead>
          <tbody>
            {!runs && <SkeletonRows cols={13} />}
            {runs?.length === 0 && <tr><td colSpan={13} className="empty">No runs yet. Press <b>New run</b> to replay a dataset.</td></tr>}
            {runs?.map((r) => (
              <tr key={r.id}>
                <td><input type="checkbox" aria-label={`Select run ${r.id}`} checked={selected.includes(r.id)} disabled={r.status !== "done"}
                  onChange={(e) => setSelected((s) => (e.target.checked ? [...s, r.id] : s.filter((x) => x !== r.id)))} /></td>
                <td>{r.id}</td>
                <td><Link href={`/runs/${r.id}`}>{r.label}</Link>{r.sweepId && <div className="small"><Link href={`/sweeps/${r.sweepId}`}>sweep {r.sweepId}</Link></div>}</td>
                <td className="small">{r.profileName} · {fmtInt(r.volume)}</td>
                <td><Badge value={r.status} /></td>
                <td className="num">{fmtMetric("rsr", r.rsr)}</td><td className="num">{fmtMetric("reconF1", r.reconF1)}</td>
                <td className="num">{fmtMetric("exceptionPrecision", r.exceptionPrecision)}</td><td className="num">{fmtMetric("prmi", r.prmi)}</td>
                <td className="num">{fmtMetric("mtrtMinutes", r.mtrtMinutes)}</td><td className="num">{fmtInt(r.wrongReversals)}</td>
                <td className="num">{fmtMs(r.simMs)}</td><td className="small">{fmtDate(r.finishedAt)}</td>
              </tr>
            ))}
          </tbody>
        </table></div>
      </div>

      <div className="card tight white">
        <h2>Sweeps</h2>
        <div className="table-wrap"><table>
          <thead><tr><th>#</th><th>Name</th><th>Parameter(s)</th><th className="num">Runs</th><th>Status</th><th>Created</th></tr></thead>
          <tbody>
            {!sweeps && <SkeletonRows rows={3} cols={6} />}
            {sweeps?.length === 0 && <tr><td colSpan={6} className="empty">No sweeps yet.</td></tr>}
            {sweeps?.map((s) => (
              <tr key={s.id}><td>{s.id}</td><td><Link href={`/sweeps/${s.id}`}>{s.name}</Link></td>
                <td className="mono">{s.parameter}{s.parameter2 ? ` × ${s.parameter2}` : ""}</td>
                <td className="num">{fmtInt(Number(s.done))} / {fmtInt(Number(s.runs))}</td><td><Badge value={s.status} /></td><td className="small">{fmtDate(s.createdAt)}</td></tr>
            ))}
          </tbody>
        </table></div>
      </div>
    </>
  );
}
