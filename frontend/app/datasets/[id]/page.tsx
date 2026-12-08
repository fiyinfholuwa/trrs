"use client";
import Link from "next/link";
import { use } from "react";
import { Run } from "@/lib/api";
import { fmtInt, fmtMetric, fmtMs, fmtNaira } from "@/lib/format";
import { Badge, ErrorBox, PageHead, Stat, useApi, PageSkeleton, SkeletonRows, Skeleton } from "@/components/ui";
import { CountBars } from "@/components/charts";

export default function DatasetDetail({ params }: { params: Promise<{ id: string }> }) {
  const { id } = use(params);
  const { data: d, error } = useApi<any>(`/datasets/${id}`);
  const { data: stats } = useApi<any>(`/datasets/${id}/stats`);
  const { data: runs } = useApi<Run[]>(`/runs?datasetId=${id}`);
  if (error) return <ErrorBox error={error} />;
  if (!d) return <PageSkeleton stats layout="detail" />;
  const c = d.conditionsJson, rt = d.runtimeJson;
  const late = stats?.partner?.find((p: any) => p.lateDelivery);
  const t1 = stats?.partner?.find((p: any) => !p.lateDelivery);
  return (
    <>
      <PageHead title={d.name} sub={<>Profile <b>{d.profileName}</b> · seed {d.seed} · <Badge value={d.status} /></>}>
        <Link className="btn" href={`/transactions?datasetId=${id}`}>Browse transactions</Link>
        <Link className="btn" href={`/experiments?datasetId=${id}`}>New run or sweep</Link>
      </PageHead>
      <div className="grid g4" style={{ marginBottom: 16 }}>
        <Stat label="Transactions" value={fmtInt(d.txCount)} hint={`generated in ${fmtMs(d.generateMs)}`} />
        <Stat label="Partner records" value={fmtInt(d.partnerCount)} hint={`written in ${fmtMs(d.writeMs)}`} />
        <Stat label="Orphan settlements" value={fmtInt(t1?.orphans)} hint={`${fmtInt(late?.count)} records arrive at T+2`} />
        <Stat label="Noisy references" value={fmtInt((t1?.noisyRefs ?? 0) + (late?.noisyRefs ?? 0))} hint={`${(c.referenceNoiseRate * 100).toFixed(1)}% noise rate`} />
      </div>
      <div className="grid g2">
        <div className="card">
          <h2>Ground-truth scenarios</h2>
          {!stats && <Skeleton h={220} r={10} />}
          {stats && <CountBars rows={[...stats.byScenario, ...(t1 ? [{ name: "Orphan", count: Number(t1.orphans) }] : [])].map((r: any) => ({ name: r.name, count: Number(r.count) }))} />}
          {stats && (
            <table style={{ marginTop: 10 }}><thead><tr><th>Channel</th><th className="num">Count</th><th className="num">Value</th></tr></thead>
              <tbody>{stats.byChannel.map((r: any) => <tr key={r.name}><td>{r.name}</td><td className="num">{fmtInt(r.count)}</td><td className="num">{fmtNaira(Number(r.amountKobo))}</td></tr>)}</tbody></table>
          )}
        </div>
        <div className="card">
          <h2>Conditions</h2>
          <table><tbody>
            <tr><td>Partner delay profile</td><td>{c.delayProfileName}</td></tr>
            <tr><td>Transient FAILED share</td><td>{(c.transientFailShare * 100).toFixed(0)}% ({c.transientMinMinutes}–{c.transientMaxMinutes} min)</td></tr>
            <tr><td>Mismatch amount share</td><td>{(c.mismatchAmountShare * 100).toFixed(0)}%</td></tr>
            <tr><td>Default timeout rate</td><td>{(rt.timeoutRate * 100).toFixed(0)}%</td></tr>
            <tr><td>Default duplicate ticks / lost acks</td><td>{(rt.duplicateTickRate * 100).toFixed(0)}% / {(rt.lostAckRate * 100).toFixed(0)}%</td></tr>
          </tbody></table>
          {c.gateways?.length > 0 && (
            <table style={{ marginTop: 10 }}>
              <thead><tr><th>Gateway</th><th>Reference</th><th>Settlement</th><th className="num">Late share</th><th className="num">Noise</th></tr></thead>
              <tbody>{c.gateways.map((g: any) => (
                <tr key={g.channel}><td>{g.name}</td><td className="small">{g.referenceField}</td>
                  <td className="small">{g.settlesNet ? `net of ${(g.feePercent * 100).toFixed(2)}%${g.feeFlatKobo ? ` + ₦${g.feeFlatKobo / 100}` : ""}${g.feeCapKobo ? `, cap ₦${(g.feeCapKobo / 100).toLocaleString("en-GB")}` : ""}${g.feeRoundedToNaira ? ", fee rounded to ₦" : ""}` : "gross"}</td>
                  <td className="num">{((g.lateSettlementShare ?? 0) * 100).toFixed(1)}%</td>
                  <td className="num">{g.referenceNoiseRate == null ? "dataset" : `${(g.referenceNoiseRate * 100).toFixed(1)}%`}</td></tr>
              ))}</tbody>
            </table>
          )}
          <details style={{ marginTop: 10 }}><summary>Full JSON</summary><pre className="mono small" style={{ whiteSpace: "pre-wrap" }}>{JSON.stringify({ dataset: c, runtime: rt }, null, 2)}</pre></details>
        </div>
      </div>
      <div className="card tight">
        <h2>Runs on this dataset</h2>
        <div className="table-wrap"><table>
          <thead><tr><th>#</th><th>Label</th><th>Status</th><th className="num">RSR</th><th className="num">Recon F1</th><th className="num">PRMI</th><th className="num">MTRT</th><th className="num">Wrong rev.</th></tr></thead>
          <tbody>
            {!runs && <SkeletonRows rows={3} cols={8} />}
            {runs?.length === 0 && <tr><td colSpan={8} className="empty">No runs yet.</td></tr>}
            {runs?.map((r) => <tr key={r.id}><td>{r.id}</td><td><Link href={`/runs/${r.id}`}>{r.label}</Link></td><td><Badge value={r.status} /></td>
              <td className="num">{fmtMetric("rsr", r.rsr)}</td><td className="num">{fmtMetric("reconF1", r.reconF1)}</td><td className="num">{fmtMetric("prmi", r.prmi)}</td>
              <td className="num">{fmtMetric("mtrtMinutes", r.mtrtMinutes)}</td><td className="num">{fmtInt(r.wrongReversals)}</td></tr>)}
          </tbody>
        </table></div>
      </div>
    </>
  );
}
