"use client";
import Link from "next/link";
import { useEffect, useState } from "react";
import { api, Dataset, Run } from "@/lib/api";
import { fmtNaira, fmtTime } from "@/lib/format";
import { Badge, ErrorBox, PageHead, Pager, useApi, useQueryParam, SkeletonRows } from "@/components/ui";

const SCENARIOS = ["Clean", "PendingThenSuccess", "DebitedFailed", "MissingSettledLate", "MissingActuallyFailed", "Mismatch", "NeverConfirmed"];

export default function Transactions() {
  const [qDs, readyDs] = useQueryParam("datasetId");
  const [qRun] = useQueryParam("runId");
  const { data: datasets } = useApi<Dataset[]>("/datasets");
  const [datasetId, setDatasetId] = useState<number | null>(null);
  const [runId, setRunId] = useState<string>("");
  const [f, setF] = useState({ status: "", scenario: "", channel: "", outcome: "", q: "" });
  const [page, setPage] = useState(1);
  const [data, setData] = useState<any>(null);
  const [err, setErr] = useState<string | null>(null);
  const { data: runs } = useApi<Run[]>(datasetId ? `/runs?datasetId=${datasetId}` : null);
  const stored = runs?.filter((r) => r.persisted && r.status === "done") ?? [];

  useEffect(() => {
    if (!readyDs || !datasets || datasetId) return;
    const id = qDs ? Number(qDs) : datasets.find((d) => d.status === "ready")?.id;
    if (id) setDatasetId(id);
    if (qRun) setRunId(qRun);
  }, [readyDs, datasets]); // eslint-disable-line react-hooks/exhaustive-deps
  useEffect(() => { if (runs && !qRun && !runId && stored[0]) setRunId(String(stored[0].id)); }, [runs]); // eslint-disable-line react-hooks/exhaustive-deps

  useEffect(() => {
    if (!datasetId) return;
    const p = new URLSearchParams({ page: String(page), pageSize: "50" });
    if (runId) p.set("runId", runId);
    Object.entries(f).forEach(([k, v]) => { if (v && (k !== "outcome" || runId)) p.set(k, v); });
    api(`/datasets/${datasetId}/transactions?${p}`).then((d) => { setData(d); setErr(null); }).catch((e) => setErr(e.message));
  }, [datasetId, runId, f, page]);

  const set = (k: keyof typeof f) => (e: React.ChangeEvent<HTMLInputElement | HTMLSelectElement>) => { setPage(1); setF({ ...f, [k]: e.target.value }); };
  return (
    <>
      <PageHead title="Transactions" sub="Internal ledger records, with the outcome of a stored run beside each one." />
      <div className="card">
        <div className="filters">
          <label className="field"><span>Dataset</span>
            <select value={datasetId ?? ""} onChange={(e) => { setDatasetId(Number(e.target.value)); setRunId(""); setPage(1); }}>
              {datasets?.filter((d) => d.status === "ready").map((d) => <option key={d.id} value={d.id}>#{d.id} {d.name}</option>)}
            </select></label>
          <label className="field"><span>Run outcome</span>
            <select value={runId} onChange={(e) => { setRunId(e.target.value); setPage(1); }}>
              <option value="">No run (raw data)</option>
              {stored.map((r) => <option key={r.id} value={r.id}>#{r.id} {r.label}</option>)}
            </select></label>
          <label className="field"><span>Initial status</span>
            <select value={f.status} onChange={set("status")}><option value="">Any</option>{["Pending", "Success", "Failed"].map((s) => <option key={s}>{s}</option>)}</select></label>
          <label className="field"><span>Scenario (truth)</span>
            <select value={f.scenario} onChange={set("scenario")}><option value="">Any</option>{SCENARIOS.map((s) => <option key={s}>{s}</option>)}</select></label>
          <label className="field"><span>Channel</span>
            <select value={f.channel} onChange={set("channel")}><option value="">Any</option>{["Transfer", "Card", "Pos", "Wallet"].map((s) => <option key={s}>{s}</option>)}</select></label>
          {runId && <label className="field"><span>Outcome</span>
            <select value={f.outcome} onChange={set("outcome")}><option value="">Any</option>{["acted", "recovered", "reversed", "escalated", "blocked", "correct", "incorrect"].map((s) => <option key={s}>{s}</option>)}</select></label>}
          <label className="field"><span>Reference or id</span><input value={f.q} onChange={set("q")} placeholder="NIP…" /></label>
        </div>
      </div>
      <ErrorBox error={err} />
      <div className="card tight">
        <div className="table-wrap"><table>
          <thead><tr><th>#</th><th>Reference</th><th>Channel</th><th className="num">Amount</th><th>Created</th><th>Initial status</th><th>Scenario</th>
            {runId && <><th>Final status</th><th>Rule</th><th className="num">Re-queries</th><th>Result</th></>}</tr></thead>
          <tbody>
            {!data && !err && (!datasets || datasets.some((d) => d.status === "ready")) && <SkeletonRows rows={10} cols={runId ? 11 : 7} />}
            {data?.rows.length === 0 && <tr><td colSpan={11} className="empty">No transactions match.</td></tr>}
            {data?.rows.map((t: any) => (
              <tr key={t.id}>
                <td>{t.id}</td>
                <td className="mono"><Link href={`/transactions/${datasetId}/${t.id}${runId ? `?runId=${runId}` : ""}`}>{t.reference}</Link></td>
                <td>{t.channel}</td><td className="num">{fmtNaira(t.amountKobo)}</td><td className="small">{fmtTime(t.createdAt)}</td>
                <td><Badge value={t.status} /></td><td className="small">{t.truthScenario}</td>
                {runId && (t.acted ? <>
                  <td><Badge value={t.finalStatus} />{t.escalated && <span className="badge warning" style={{ marginLeft: 4 }}><span className="dot" />escalated</span>}{t.blocked && <span className="badge serious" style={{ marginLeft: 4 }}><span className="dot" />blocked</span>}</td>
                  <td>{t.resolvedBy ?? "–"}</td><td className="num">{t.requeryCount}</td>
                  <td>{t.correct ? <span className="badge good"><span className="dot" />correct</span> : <span className="badge critical"><span className="dot" />incorrect</span>}</td>
                </> : <td colSpan={4} className="muted small">Reconciled (R5), no action needed</td>)}
              </tr>
            ))}
          </tbody>
        </table></div>
        {data && <Pager page={page} pageSize={data.pageSize} total={data.total} onPage={setPage} />}
      </div>
    </>
  );
}
