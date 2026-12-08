"use client";
import Link from "next/link";
import { use, useEffect, useState } from "react";
import { METRICS } from "@/lib/api";
import { fmtInt, fmtMetric } from "@/lib/format";
import { Badge, ErrorBox, JobProgress, PageHead, useApi, PageSkeleton } from "@/components/ui";
import { MetricBars, SweepLineChart } from "@/components/charts";

export default function SweepDetail({ params }: { params: Promise<{ id: string }> }) {
  const { id } = use(params);
  const { data, error, reload } = useApi<any>(`/sweeps/${id}`);
  const { data: jobs } = useApi<any[]>("/jobs?limit=50");
  const [shown, setShown] = useState<string[]>(["rsr", "prmi", "mtrtMinutes", "exceptionPrecision", "wrongReversals", "statusQueries"]);
  const job = jobs?.find((j) => j.kind === "sweep" && j.refId === Number(id) && (j.status === "running" || j.status === "queued"));

  useEffect(() => {
    if (data?.sweep.status !== "running" && data?.sweep.status !== "queued") return;
    const t = setInterval(reload, 4000); return () => clearInterval(t);
  }, [data?.sweep.status, reload]);

  if (error) return <ErrorBox error={error} />;
  if (!data) return <PageSkeleton stats layout="detail" />;
  const s = data.sweep, pts: any[] = data.points;
  const byDataset = s.parameter === "dataset";
  const p2 = s.parameter2 as string | null;
  const xs: string[] = Array.from(new Set(pts.map((p) => String(p.value))));
  const groups: string[] = p2 ? Array.from(new Set(pts.map((p) => String(p.value2)))) : [""];

  function rowsFor(metric: string) {
    return xs.map((x) => {
      const o: any = { x: byDataset ? (pts.find((p) => String(p.value) === x)?.profileName ?? x) : x };
      for (const g of groups) { const pt = pts.find((p) => String(p.value) === x && String(p.value2 ?? "") === g); o[`g${g}`] = pt ? pt[metric] : null; }
      return o;
    });
  }
  const series = groups.map((g) => ({ key: `g${g}`, name: p2 ? `${p2.split(".")[1]} = ${g}` : (METRICS.find((m) => m.key === "rsr")?.label ?? "") }));

  function exportCsv() {
    const cols = ["value", "value2", "n", ...METRICS.flatMap((m) => [m.key, m.key + "Sd"])];
    const csv = [cols.join(","), ...pts.map((p) => cols.map((c) => p[c] ?? "").join(","))].join("\n");
    const a = document.createElement("a");
    a.href = URL.createObjectURL(new Blob([csv], { type: "text/csv" })); a.download = `sweep-${id}.csv`; a.click();
  }

  return (
    <>
      <PageHead title={s.name} sub={<><span className="mono">{s.parameter}</span> = {JSON.stringify(s.values)}{p2 && <> × <span className="mono">{p2}</span> = {JSON.stringify(s.values2)}</>} · {s.repeats} repeat(s) · <Badge value={s.status} /></>}>
        <button onClick={exportCsv} disabled={pts.length === 0}>Export CSV</button>
      </PageHead>
      {job && <div className="card"><JobProgress jobId={job.id} onDone={reload} /></div>}
      <div className="card">
        <div className="row small">
          <span className="muted">Metrics:</span>
          {METRICS.map((m) => (
            <label key={m.key}><input type="checkbox" checked={shown.includes(m.key)} onChange={(e) => setShown((s) => (e.target.checked ? [...s, m.key] : s.filter((x) => x !== m.key)))} />{m.label}</label>
          ))}
        </div>
      </div>
      {pts.length === 0 ? <p className="muted">No finished runs yet.</p> : (
        <div className="grid g2">
          {METRICS.filter((m) => shown.includes(m.key)).map((m) => (
            <div className="card" key={m.key}>
              <h2>{m.label}{m.unit === "min" ? " (minutes)" : ""} <span className="muted small">({m.higherIsBetter ? "higher is better" : "lower is better"})</span></h2>
              <div className="muted small" style={{ marginBottom: 4 }}>x: {byDataset ? "dataset profile" : s.parameter}</div>
              {byDataset || (xs.length > 0 && isNaN(Number(xs[0])))
                ? <MetricBars metric={m.key} sdKey={s.repeats > 1} rows={xs.map((x) => { const pt = pts.find((p) => String(p.value) === x); return { name: byDataset ? pt?.profileName ?? x : x, value: pt?.[m.key], sd: pt?.[m.key + "Sd"] }; })} />
                : <SweepLineChart rows={rowsFor(m.key)} xKey="x" metric={m.key} series={series.map((x) => ({ ...x, name: p2 ? x.name : m.label }))} />}
            </div>
          ))}
        </div>
      )}
      <div className="card tight">
        <h2>Points (mean{s.repeats > 1 ? " ± sd over repeats" : ""})</h2>
        <div className="table-wrap"><table>
          <thead><tr><th>{byDataset ? "Dataset" : s.parameter}</th>{p2 && <th>{p2}</th>}<th className="num">n</th>{METRICS.map((m) => <th key={m.key} className="num">{m.label}</th>)}</tr></thead>
          <tbody>{pts.map((p, i) => (
            <tr key={i}><td>{byDataset ? `#${p.value} ${p.profileName}` : p.value}</td>{p2 && <td>{p.value2}</td>}<td className="num">{p.n}</td>
              {METRICS.map((m) => <td key={m.key} className="num">{fmtMetric(m.key, p[m.key])}{s.repeats > 1 && <div className="muted small">± {fmtMetric(m.key, p[m.key + "Sd"])}</div>}</td>)}</tr>
          ))}</tbody>
        </table></div>
      </div>
      <div className="card tight">
        <h2>Runs</h2>
        <div className="table-wrap"><table>
          <thead><tr><th>#</th><th>Label</th><th>Status</th><th className="num">RSR</th><th className="num">PRMI</th><th className="num">MTRT</th><th className="num">Queries</th></tr></thead>
          <tbody>{data.runs.map((r: any) => (
            <tr key={r.id}><td>{r.id}</td><td><Link href={`/runs/${r.id}`}>{r.label}</Link></td><td><Badge value={r.status} /></td>
              <td className="num">{fmtMetric("rsr", r.rsr)}</td><td className="num">{fmtMetric("prmi", r.prmi)}</td><td className="num">{fmtMetric("mtrtMinutes", r.mtrtMinutes)}</td><td className="num">{fmtInt(r.statusQueries)}</td></tr>
          ))}</tbody>
        </table></div>
      </div>
    </>
  );
}
