"use client";
import Link from "next/link";
import { use } from "react";
import { METRICS, Run } from "@/lib/api";
import { fmtDate, fmtInt, fmtMetric, fmtMs, fmtNum, fmtPct } from "@/lib/format";
import { Badge, ErrorBox, PageHead, Stat, useApi, PageSkeleton } from "@/components/ui";

const ELIGIBLE = ["PendingThenSuccess", "DebitedFailed", "MissingSettledLate", "MissingActuallyFailed"];

export default function RunDetail({ params }: { params: Promise<{ id: string }> }) {
  const { id } = use(params);
  const { data: r, error } = useApi<Run>(`/runs/${id}`);
  if (error) return <ErrorBox error={error} />;
  if (!r) return <PageSkeleton stats layout="detail" />;
  const m = r.metrics;
  return (
    <>
      <PageHead title={`Run #${r.id}: ${r.label}`} sub={<>Dataset <Link href={`/datasets/${r.datasetId}`}>{r.datasetName}</Link> · {fmtInt(r.volume)} records · <Badge value={r.status} /> · finished {fmtDate(r.finishedAt)}</>}>
        {r.persisted && <Link className="btn" href={`/exceptions?runId=${r.id}`}>Exception queue</Link>}
        {r.persisted && <Link className="btn" href={`/transactions?datasetId=${r.datasetId}&runId=${r.id}`}>Transactions</Link>}
      </PageHead>
      {r.error && <ErrorBox error={r.error} />}
      {!r.persisted && r.status === "done" && <div className="alert note">This run stored metrics only. Start a run with “Store outcomes” to browse its transactions and exception queue.</div>}
      {m && (
        <>
          <div className="grid g4" style={{ marginBottom: 16 }}>
            <Stat label="Recovery success rate" value={fmtMetric("rsr", r.rsr)} hint={`${fmtInt(m.recoveredCorrectly)} of ${fmtInt(m.eligible)} recoverable`} />
            <Stat label="Reconciliation F1" value={fmtMetric("reconF1", r.reconF1)} hint={`TP ${fmtInt(m.tp)} · FP ${fmtInt(m.fp)} · FN ${fmtInt(m.fn)}`} />
            <Stat label="Reduction in manual effort" value={fmtMetric("prmi", r.prmi)} hint={`${fmtInt(m.manualCases ?? m.exceptionsRaised)} manual cases for ${fmtInt(m.anomalous)} anomalies`} />
            <Stat label="Mean time to resolve" value={fmtMetric("mtrtMinutes", r.mtrtMinutes)} hint={`median ${fmtNum(m.medianMinutes)} · p95 ${fmtNum(m.p95Minutes)} min`} />
          </div>
          <div className="grid g2">
            <div className="card">
              <h2>Outcome by scenario</h2>
              <table><thead><tr><th>Scenario</th><th className="num">Count</th><th className="num">Handled correctly</th><th className="num">Rate</th><th className="num">MTRT</th></tr></thead>
                <tbody>{Object.keys(m.scenarioCounts).map((k) => (
                  <tr key={k}><td>{k}{ELIGIBLE.includes(k) && <span className="badge info" style={{ marginLeft: 6 }}>recoverable</span>}</td>
                    <td className="num">{fmtInt(m.scenarioCounts[k])}</td><td className="num">{fmtInt(m.correctByScenario[k] ?? 0)}</td>
                    <td className="num">{fmtPct(m.recoveryRateByScenario[k])}</td><td className="num">{m.mtrtByScenario[k] != null ? `${fmtNum(m.mtrtByScenario[k])} min` : "–"}</td></tr>
                ))}</tbody></table>
            </div>
            <div className="card">
              <h2>All metrics</h2>
              <table><tbody>
                {METRICS.map((x) => <tr key={x.key}><td>{x.label}</td><td className="num"><b>{fmtMetric(x.key, (r as any)[x.key])}</b></td></tr>)}
                <tr><td>Reconciliation accuracy</td><td className="num">{fmtPct(m.reconAccuracy, 2)}</td></tr>
                <tr><td>Recoverable items escalated</td><td className="num">{fmtInt(m.eligibleEscalated)}</td></tr>
                <tr><td>Mean time to escalate</td><td className="num">{fmtNum(m.meanTimeToEscalateMinutes)} min</td></tr>
                <tr><td>Status-query timeouts</td><td className="num">{fmtInt(m.queryTimeouts)}</td></tr>
                <tr><td>Duplicate reversals blocked (idempotency)</td><td className="num">{fmtInt(m.duplicateReversalAttemptsBlocked)}</td></tr>
                <tr><td>Max reversal effects per transaction</td><td className="num">{m.maxReversalEffectsPerTx}</td></tr>
                <tr><td>Rule firings</td><td className="num">{Object.entries(m.firingsByRule ?? {}).map(([k, v]) => `${k} ${fmtInt(v as number)}`).join(" · ")}</td></tr>
                <tr><td>Load / simulate / store</td><td className="num">{fmtMs(r.loadMs)} / {fmtMs(r.simMs)} / {fmtMs(r.persistMs)}</td></tr>
              </tbody></table>
            </div>
          </div>
          {m.byGateway?.length > 0 && (
            <div className="card tight">
              <h2>Results by gateway</h2>
              <div className="table-wrap"><table>
                <thead><tr><th>Gateway</th><th className="num">Transactions</th><th className="num">Recoverable</th><th className="num">RSR</th>
                  <th className="num">Recon precision</th><th className="num">Recon recall</th><th className="num">Recon F1</th><th className="num">Exceptions</th>
                  <th className="num">Exc. precision</th><th className="num">Manual cases</th><th className="num">PRMI</th><th className="num">MTRT</th>
                  <th className="num">Wrong rev.</th><th className="num">TSQ calls</th><th className="num">Timeouts</th></tr></thead>
                <tbody>{m.byGateway.map((g: any) => (
                  <tr key={g.gateway}><td style={{ whiteSpace: "nowrap" }}>{g.gateway}</td><td className="num">{fmtInt(g.transactions)}</td><td className="num">{fmtInt(g.eligible)}</td>
                    <td className="num">{fmtPct(g.rsr, 2)}</td><td className="num">{fmtPct(g.reconPrecision, 2)}</td><td className="num">{fmtPct(g.reconRecall, 2)}</td>
                    <td className="num">{fmtPct(g.reconF1, 2)}</td><td className="num">{fmtInt(g.exceptionsRaised)}</td><td className="num">{fmtPct(g.exceptionPrecision, 2)}</td>
                    <td className="num">{fmtInt(g.manualCases)}</td><td className="num">{fmtPct(g.prmi, 2)}</td><td className="num">{fmtNum(g.mtrtMinutes)} min</td>
                    <td className="num">{fmtInt(g.wrongReversals)}</td><td className="num">{fmtInt(g.statusQueries)}</td><td className="num">{fmtInt(g.queryTimeouts)}</td></tr>
                ))}</tbody>
              </table></div>
            </div>
          )}
          <div className="grid g2">
            <div className="card">
              <h2>Exception queue quality</h2>
              <table><thead><tr><th>Group</th><th className="num">Cases</th><th className="num">Genuinely needed a person</th></tr></thead>
                <tbody>
                  {Object.entries(m.exceptionsByPriority ?? {}).map(([k, v]) => <tr key={k}><td>Priority {k}</td><td className="num">{fmtInt(v as number)}</td><td className="num">{fmtPct(m.exceptionPrecisionByPriority?.[k], 2)}</td></tr>)}
                  {Object.entries(m.exceptionsByType ?? {}).map(([k, v]) => <tr key={k}><td>{k}</td><td className="num">{fmtInt(v as number)}</td><td className="num">{fmtPct(m.exceptionPrecisionByType?.[k], 2)}</td></tr>)}
                </tbody></table>
              <p className="small muted" style={{ marginTop: 8 }}>
                {fmtPct(m.justifiedShareInHigh, 1)} of the cases that genuinely needed a person were marked High priority.
                {" "}{fmtInt(m.unresolvedAtEnd)} anomalies were left unresolved with no exception raised.
              </p>
            </div>
            <div className="card">
              <h2>Manual workload</h2>
              <table><tbody>
                <tr><td>Anomalies in the data</td><td className="num">{fmtInt(m.anomalous)}</td></tr>
                <tr><td>Resolved automatically (R2/R3)</td><td className="num">{fmtInt(m.resolvedAutomatically)}</td></tr>
                <tr><td>Exceptions raised</td><td className="num">{fmtInt(m.exceptionsRaised)}</td></tr>
                <tr><td>Unresolved, no exception</td><td className="num">{fmtInt(m.unresolvedAtEnd)}</td></tr>
                <tr><td><b>Manual cases</b></td><td className="num"><b>{fmtInt(m.manualCases)}</b></td></tr>
              </tbody></table>
            </div>
          </div>
          <div className="grid g2">
            <div className="card">
              <h2>Nightly reconciliation (T+1 02:00)</h2>
              <table><tbody>{Object.entries(m.recon).map(([k, v]) => <tr key={k}><td>{k.replace("_", " ")}</td><td className="num">{fmtInt(v as number)}</td></tr>)}</tbody></table>
            </div>
            <div className="card">
              <h2>Parameters</h2>
              <table><tbody>
                {r.engine && Object.entries(r.engine).map(([k, v]) => <tr key={k}><td className="mono">engine.{k}</td><td className="num">{String(v)}</td></tr>)}
                {r.runtime && Object.entries(r.runtime).map(([k, v]) => <tr key={k}><td className="mono">runtime.{k}</td><td className="num">{v && typeof v === "object" ? Object.entries(v).map(([a, b]) => `${a} ×${b}`).join(", ") || "–" : String(v)}</td></tr>)}
              </tbody></table>
            </div>
          </div>
        </>
      )}
    </>
  );
}
