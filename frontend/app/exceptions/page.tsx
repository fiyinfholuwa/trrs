"use client";
import Link from "next/link";
import { useEffect, useState } from "react";
import { api, canRun, Run } from "@/lib/api";
import { fmtDate, fmtInt, fmtNaira } from "@/lib/format";
import { Badge, ErrorBox, Modal, PageHead, Pager, useApi, useQueryParam, SkeletonRows } from "@/components/ui";
import { useUser } from "@/components/Shell";

export default function Exceptions() {
  const user = useUser();
  const [qRun, ready] = useQueryParam("runId");
  const { data: runs } = useApi<Run[]>("/runs?limit=300");
  const stored = runs?.filter((r) => r.persisted && r.status === "done") ?? [];
  const [runId, setRunId] = useState<number | null>(null);
  const [f, setF] = useState({ type: "", status: "Open", priority: "", justified: "" });
  const [page, setPage] = useState(1);
  const [data, setData] = useState<any>(null);
  const [summary, setSummary] = useState<any[]>([]);
  const [err, setErr] = useState<string | null>(null);
  const [resolving, setResolving] = useState<any>(null);
  const [resolution, setResolution] = useState("ConfirmedSuccess");
  const [note, setNote] = useState("");
  const { data: meta } = useApi<any>("/meta");

  useEffect(() => { if (ready && runs && !runId) { const id = qRun ? Number(qRun) : stored[0]?.id; if (id) setRunId(id); } }, [ready, runs]); // eslint-disable-line react-hooks/exhaustive-deps
  const load = () => {
    if (!runId) return;
    const p = new URLSearchParams({ page: String(page), pageSize: "50" });
    Object.entries(f).forEach(([k, v]) => v && p.set(k, v));
    api(`/runs/${runId}/exceptions?${p}`).then((d) => { setData(d); setErr(null); }).catch((e) => setErr(e.message));
    api<any[]>(`/runs/${runId}/exceptions/summary`).then(setSummary).catch(() => {});
  };
  useEffect(load, [runId, f, page]); // eslint-disable-line react-hooks/exhaustive-deps

  async function resolve() {
    try {
      await api(`/exceptions/${resolving.id}/resolve`, { method: "POST", body: { resolution, note: note || undefined } });
      setResolving(null); setNote(""); load();
    } catch (e: any) { setErr(e.message); }
  }

  const set = (k: keyof typeof f) => (e: React.ChangeEvent<HTMLSelectElement>) => { setPage(1); setF({ ...f, [k]: e.target.value }); };
  const totals = (t: string) => summary.filter((s) => s.type === t).reduce((a, s) => ({ n: a.n + Number(s.count), open: a.open + (s.status === "Open" ? Number(s.count) : 0) }), { n: 0, open: 0 });
  const run = stored.find((r) => r.id === runId);

  return (
    <>
      <PageHead title="Exception queue" sub="Cases the rules could not settle automatically: unknown status (R4), mismatches (R8) and orphan settlements (R7)." />
      {ready && runs && stored.length === 0 && <div className="alert note">No run has stored outcomes yet. Start a run with “Store outcomes” ticked on <Link href="/experiments">Runs &amp; sweeps</Link>.</div>}
      <div className="card">
        <div className="filters">
          <label className="field" style={{ minWidth: 280 }}><span>Run</span>
            <select value={runId ?? ""} onChange={(e) => { setRunId(Number(e.target.value)); setPage(1); }}>
              {stored.map((r) => <option key={r.id} value={r.id}>#{r.id} {r.label} ({r.profileName}, {fmtInt(r.volume)})</option>)}
            </select></label>
          <label className="field"><span>Type</span><select value={f.type} onChange={set("type")}><option value="">Any</option><option>UnknownStatus</option><option>Mismatch</option><option>Orphan</option></select></label>
          <label className="field"><span>Status</span><select value={f.status} onChange={set("status")}><option value="">Any</option><option>Open</option><option>Resolved</option></select></label>
          <label className="field"><span>Priority</span><select value={f.priority} onChange={set("priority")}><option value="">Any</option><option>High</option><option>Medium</option></select></label>
          <label className="field"><span>Justified (truth)</span><select value={f.justified} onChange={set("justified")}><option value="">Any</option><option value="true">Needed a person</option><option value="false">Avoidable</option></select></label>
        </div>
        {summary.length > 0 && (
          <div className="row small">
            {["UnknownStatus", "Mismatch", "Orphan"].map((t) => { const x = totals(t); return <span key={t} className="badge">{t}: {fmtInt(x.open)} open of {fmtInt(x.n)}</span>; })}
            {run && <span className="muted">Exception precision for this run: {run.exceptionPrecision?.toFixed(1)}%</span>}
          </div>
        )}
      </div>
      <ErrorBox error={err} />
      <div className="card tight white">
        <div className="table-wrap"><table>
          <thead><tr><th>#</th><th>Type</th><th>Priority</th><th>Rule</th><th>Reference</th><th className="num">Amount</th><th>Evidence</th><th>Raised</th><th>Status</th><th></th></tr></thead>
          <tbody>
            {!data && !err && (!runs || stored.length > 0) && <SkeletonRows rows={8} cols={10} />}
            {data?.rows.length === 0 && <tr><td colSpan={10} className="empty">No cases match.</td></tr>}
            {data?.rows.map((e: any) => (
              <tr key={e.id}>
                <td>{e.id}</td><td>{e.type}</td><td><Badge value={e.priority} /></td><td>{e.ruleCode}</td>
                <td className="mono small">{e.txId && run ? <Link href={`/transactions/${run.datasetId}/${e.txId}?runId=${runId}`}>{e.reference}</Link> : e.partnerReference}</td>
                <td className="num">{fmtNaira(e.amountKobo)}</td><td className="small">{e.evidence}</td><td className="small">{fmtDate(e.raisedAt)}</td>
                <td><Badge value={e.status} />{e.resolution && <div className="small muted">{e.resolution} · {e.resolvedBy}</div>}</td>
                <td>{e.status === "Open" && canRun(user) && <button className="small" onClick={() => setResolving(e)}>Resolve</button>}</td>
              </tr>
            ))}
          </tbody>
        </table></div>
        {data && <Pager page={page} pageSize={data.pageSize} total={data.total} onPage={setPage} />}
      </div>
      {resolving && (
        <Modal title={`Resolve case #${resolving.id}`} sub="Record what you decided after checking with the partner." onClose={() => setResolving(null)}
          footer={<><button onClick={() => setResolving(null)}>Cancel</button><button className="primary" onClick={resolve}>Resolve case</button></>}>
          <ErrorBox error={err} />
          <p className="small">{resolving.type} · {resolving.evidence}</p>
          <label className="field"><span>Resolution</span>
            <select value={resolution} onChange={(e) => setResolution(e.target.value)}>{meta?.resolutions.map((r: string) => <option key={r}>{r}</option>)}</select></label>
          <label className="field" style={{ marginBottom: 0 }}><span>Note (kept in the audit trail)</span><textarea rows={3} value={note} onChange={(e) => setNote(e.target.value)} /></label>
        </Modal>
      )}
    </>
  );
}
