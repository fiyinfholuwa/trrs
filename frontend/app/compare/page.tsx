"use client";
import Link from "next/link";
import { useEffect, useState } from "react";
import { api, METRICS, Run } from "@/lib/api";
import { fmtInt, fmtMetric } from "@/lib/format";
import { ErrorBox, PageHead, useApi, useQueryParam, Skeleton, SkeletonCard, SkeletonTable } from "@/components/ui";
import { MetricBars } from "@/components/charts";

export default function Compare() {
  const [ids, ready] = useQueryParam("ids");
  const [text, setText] = useState("");
  const [data, setData] = useState<{ runs: Run[] } | null>(null);
  const [err, setErr] = useState<string | null>(null);
  const { data: recent } = useApi<Run[]>("/runs?limit=30");

  const [loading, setLoading] = useState(false);
  async function load(list: string) {
    if (!list) return;
    setLoading(true);
    try { setData(await api(`/runs/compare?ids=${encodeURIComponent(list)}`)); setErr(null); window.history.replaceState(null, "", `/compare?ids=${list}`); }
    catch (e: any) { setErr(e.message); }
    finally { setLoading(false); }
  }
  useEffect(() => { if (ready && ids) { setText(ids); load(ids); } }, [ready]); // eslint-disable-line react-hooks/exhaustive-deps

  const runs = data?.runs.filter((r) => r.status === "done") ?? [];
  const name = (r: Run) => `#${r.id} ${r.label}`;
  const params = runs.length ? Object.keys({ ...runs[0].engine, ...runs[0].runtime }) : [];
  const varying = params.filter((p) => new Set(runs.map((r) => String((r.engine as any)?.[p] ?? (r.runtime as any)?.[p]))).size > 1);

  return (
    <>
      <PageHead title="Compare runs" sub="Put any runs side by side, for example the same parameters on different test profiles." />
      <div className="card">
        <div className="filters">
          <label className="field" style={{ flex: 1 }}><span>Run ids</span><input value={text} onChange={(e) => setText(e.target.value)} placeholder="e.g. 3, 7, 12" /></label>
          <button className="primary" onClick={() => load(text.replace(/\s+/g, ""))}>Compare</button>
        </div>
        {!recent && <Skeleton w={320} h={22} />}
        {recent && <div className="small muted">Recent: {recent.filter((r) => r.status === "done").slice(0, 12).map((r) => (
          <button key={r.id} className="small" style={{ margin: "2px 4px 2px 0" }} onClick={() => setText((t) => (t ? `${t},${r.id}` : String(r.id)))}>#{r.id}</button>))}</div>}
      </div>
      <ErrorBox error={err} />
      {loading && <><SkeletonTable rows={4} cols={8} /><SkeletonCard height={240} /></>}
      {!loading && runs.length > 0 && (
        <>
          <div className="card tight">
            <div className="table-wrap"><table>
              <thead><tr><th>Run</th><th>Dataset</th>{varying.map((p) => <th key={p} className="mono">{p}</th>)}{METRICS.map((m) => <th key={m.key} className="num">{m.label}</th>)}</tr></thead>
              <tbody>{runs.map((r) => (
                <tr key={r.id}><td><Link href={`/runs/${r.id}`}>{name(r)}</Link></td><td className="small">{r.profileName} · {fmtInt(r.volume)}</td>
                  {varying.map((p) => <td key={p}>{String((r.engine as any)?.[p] ?? (r.runtime as any)?.[p])}</td>)}
                  {METRICS.map((m) => {
                    const vals = runs.map((x) => (x as any)[m.key] as number);
                    const best = m.higherIsBetter ? Math.max(...vals) : Math.min(...vals);
                    const v = (r as any)[m.key];
                    return <td key={m.key} className="num" style={{ fontWeight: v === best ? 700 : 400 }}>{fmtMetric(m.key, v)}</td>;
                  })}</tr>
              ))}</tbody>
            </table></div>
            <div className="small muted" style={{ padding: "8px 14px" }}>Bold marks the best value in each column. Parameter columns show only those that differ.</div>
          </div>
          <p className="muted small">Bars are labelled by run id; the table above gives each run’s full label and parameters.</p>
          <div className="grid g2">
            {METRICS.map((m) => (
              <div className="card" key={m.key}>
                <h2>{m.label}{m.unit === "min" ? " (minutes)" : ""} <span className="muted small">({m.higherIsBetter ? "higher is better" : "lower is better"})</span></h2>
                <MetricBars metric={m.key} rows={runs.map((r) => ({ name: `#${r.id}`, value: (r as any)[m.key] }))} />
              </div>
            ))}
          </div>
        </>
      )}
    </>
  );
}
