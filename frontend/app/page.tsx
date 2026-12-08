"use client";
import Link from "next/link";
import { METRICS, Run } from "@/lib/api";
import { fmtInt, fmtMetric, fmtMs } from "@/lib/format";
import { Badge, ErrorBox, JobProgress, PageHead, Stat, useApi, PageSkeleton } from "@/components/ui";
import { SweepLineChart } from "@/components/charts";

type Dash = {
  counts: { datasets: number; records: number; runs: number; sweeps: number; activeJobs: number };
  latestRun: (Run & { metrics: any }) | null;
  exceptionQueue: { type: string; priority: string; open: number; resolved: number }[] | null;
  recentRuns: Run[];
  activeJobs: { id: string }[];
};

export default function Dashboard() {
  const { data, error, reload } = useApi<Dash>("/dashboard");
  if (error) return <ErrorBox error={error} />;
  if (!data) return <PageSkeleton stats layout="dashboard" />;
  const r = data.latestRun;
  const trend = [...data.recentRuns].reverse().map((x) => ({ name: `#${x.id}`, rsr: x.rsr, prmi: x.prmi, reconF1: x.reconF1 }));

  return (
    <>
      <PageHead title="Dashboard" sub={r ? <>Latest run <Link href={`/runs/${r.id}`}>#{r.id} {r.label}</Link> on {r.datasetName} ({fmtInt(r.volume)} records)</> : "No runs yet"} />
      {data.activeJobs.length > 0 && (
        <div className="card"><h2>Running now</h2>{data.activeJobs.map((j) => <JobProgress key={j.id} jobId={j.id} onDone={reload} />)}</div>
      )}
      {!r && (
        <div className="alert note">
          Start by generating a dataset on the <Link href="/datasets">Datasets</Link> page (pick a test profile and a volume up to 2,000,000),
          then run it from <Link href="/experiments">Runs &amp; sweeps</Link>.
        </div>
      )}
      <div className="grid g4" style={{ marginBottom: 16 }}>
        <Stat label="Datasets ready" value={fmtInt(data.counts.datasets)} hint={`${fmtInt(data.counts.records)} records in MySQL`} />
        <Stat label="Completed runs" value={fmtInt(data.counts.runs)} hint={`${fmtInt(data.counts.sweeps)} parameter sweeps`} />
        <Stat label="Recovery success rate" value={fmtMetric("rsr", r?.rsr)} hint="Latest run" />
        <Stat label="Reduction in manual effort" value={fmtMetric("prmi", r?.prmi)} hint="Latest run" />
      </div>
      {r && (
        <div className="grid g2">
          <div className="card">
            <h2>Latest run metrics</h2>
            <table><tbody>
              {METRICS.map((m) => <tr key={m.key}><td>{m.label}<div className="muted small">{m.help}</div></td><td className="num"><b>{fmtMetric(m.key, (r as any)[m.key])}</b></td></tr>)}
              <tr><td>Simulation time</td><td className="num">{fmtMs(r.simMs)}</td></tr>
            </tbody></table>
          </div>
          <div>
            <div className="card">
              <div className="card-head"><h2>Exception queue (latest stored run)</h2>{data.exceptionQueue && <Link href={`/exceptions?runId=${r.id}`}>Open queue</Link>}</div>
              {!data.exceptionQueue ? <p className="muted">The latest run did not store outcomes. Run with “Store outcomes” ticked to browse its queue.</p> : (
                <table><thead><tr><th>Type</th><th>Priority</th><th className="num">Open</th><th className="num">Resolved</th></tr></thead>
                  <tbody>{data.exceptionQueue.map((q) => <tr key={q.type + q.priority}><td>{q.type}</td><td><Badge value={q.priority} /></td><td className="num">{fmtInt(q.open)}</td><td className="num">{fmtInt(q.resolved)}</td></tr>)}</tbody></table>
              )}
            </div>
            {trend.length > 1 && (
              <div className="card">
                <h2>Recent runs</h2>
                <SweepLineChart rows={trend} xKey="name" metric="rsr" height={200}
                  series={[{ key: "rsr", name: "Recovery success rate" }, { key: "prmi", name: "Reduction in manual effort" }, { key: "reconF1", name: "Reconciliation F1" }]} />
              </div>
            )}
          </div>
        </div>
      )}
    </>
  );
}
