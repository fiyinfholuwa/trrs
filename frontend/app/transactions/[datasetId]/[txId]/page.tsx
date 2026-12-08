"use client";
import Link from "next/link";
import { use } from "react";
import { fmtDate, fmtNaira } from "@/lib/format";
import { Badge, ErrorBox, PageHead, useApi, useQueryParam, PageSkeleton } from "@/components/ui";

export default function TxDetail({ params }: { params: Promise<{ datasetId: string; txId: string }> }) {
  const { datasetId, txId } = use(params);
  const [runId, ready] = useQueryParam("runId");
  const { data, error } = useApi<any>(ready ? `/datasets/${datasetId}/transactions/${txId}${runId ? `?runId=${runId}` : ""}` : null, [ready]);
  if (error) return <ErrorBox error={error} />;
  if (!data) return <PageSkeleton stats layout="detail" />;
  const t = data.transaction, o = data.outcome;
  return (
    <>
      <PageHead title={`Transaction ${t.id}`} sub={<span className="mono">{t.reference}</span>}>
        <Link className="btn" href={`/transactions?datasetId=${datasetId}${runId ? `&runId=${runId}` : ""}`}>Back to list</Link>
      </PageHead>
      <div className="grid g3">
        <div className="card">
          <h2>Internal record</h2>
          <table><tbody>
            <tr><td>Channel</td><td>{t.channel}</td></tr>
            <tr><td>Amount</td><td>{fmtNaira(t.amountKobo)}</td></tr>
            <tr><td>Created</td><td>{fmtDate(t.createdAt)}</td></tr>
            <tr><td>Initial status</td><td><Badge value={t.status} /></td></tr>
            <tr><td>Customer debited</td><td>{t.debited ? "Yes" : "No"}</td></tr>
            <tr><td>Idempotency key</td><td className="mono small">{t.idempotencyKey}</td></tr>
          </tbody></table>
        </div>
        <div className="card">
          <h2>Ground truth <span className="muted small">(scoring only)</span></h2>
          <table><tbody>
            <tr><td>Scenario</td><td>{t.truthScenario}</td></tr>
            <tr><td>Partner final answer</td><td>{t.truthNeverConfirmed ? "never confirms" : t.truthFinal}</td></tr>
            <tr><td>Known to partner from</td><td>{fmtDate(t.truthKnownAt)}</td></tr>
            <tr><td>Transient FAILED until</td><td>{fmtDate(t.truthTransientUntil)}</td></tr>
          </tbody></table>
        </div>
        <div className="card">
          <h2>Partner settlement records</h2>
          {data.partnerRecords.length === 0 ? <p className="muted">No partner record carries this reference.</p> : data.partnerRecords.map((p: any) => (
            <table key={p.id} style={{ marginBottom: 8 }}><tbody>
              <tr><td>Partner</td><td>{p.partner}</td></tr>
              <tr><td>Reference as sent</td><td className="mono small">“{p.reference}”</td></tr>
              <tr><td>Amount</td><td>{fmtNaira(p.amountKobo)}{p.amountKobo !== t.amountKobo && <span className="badge critical" style={{ marginLeft: 6 }}><span className="dot" />differs</span>}</td></tr>
              <tr><td>Status</td><td><Badge value={p.status} /></td></tr>
              <tr><td>File</td><td>{p.lateDelivery ? "T+2 (late)" : "T+1"}</td></tr>
            </tbody></table>
          ))}
        </div>
      </div>
      {runId && (
        <div className="grid g2">
          <div className="card">
            <h2>Outcome in run #{runId}</h2>
            {!o ? <p>Matched the partner file at reconciliation (R5). No recovery action was needed.</p> : (
              <table><tbody>
                <tr><td>Final status</td><td><Badge value={o.finalStatus} /></td></tr>
                <tr><td>Resolved by</td><td>{o.resolvedBy ?? "–"} at {fmtDate(o.resolvedAt)}</td></tr>
                <tr><td>Detected</td><td>{fmtDate(o.detectedAt)}</td></tr>
                <tr><td>Status queries made</td><td>{o.requeryCount} (last answer {o.lastPartner})</td></tr>
                <tr><td>Escalated / blocked</td><td>{o.escalated ? "Yes" : "No"} / {o.blocked ? "Yes" : "No"}</td></tr>
                <tr><td>Handled correctly</td><td>{o.correct ? <span className="badge good"><span className="dot" />yes</span> : <span className="badge critical"><span className="dot" />no</span>}</td></tr>
              </tbody></table>
            )}
            {data.actions?.length > 0 && <><h3 style={{ marginTop: 14 }}>Recovery actions</h3>
              <table><tbody>{data.actions.map((a: any, i: number) => <tr key={i}><td>{a.action}</td><td>{a.ruleCode}</td><td className="mono small">{a.idempotencyKey}</td><td className="small">{fmtDate(a.at)}</td></tr>)}</tbody></table></>}
            {data.exceptions?.length > 0 && <><h3 style={{ marginTop: 14 }}>Exceptions</h3>
              <table><tbody>{data.exceptions.map((e: any) => <tr key={e.id}><td>{e.type}</td><td><Badge value={e.priority} /></td><td><Badge value={e.status} /></td><td className="small">{e.evidence}</td></tr>)}</tbody></table></>}
          </div>
          <div className="card">
            <h2>Audit trail</h2>
            {data.audit?.length ? (
              <ul className="timeline">{data.audit.map((a: any, i: number) => (
                <li key={i}><div className="t">{fmtDate(a.at)} · {a.actor}</div><div><b>{a.action}</b> <span className="muted">{a.detail}</span></div></li>
              ))}</ul>
            ) : <p className="muted">No audit entries stored for this transaction.</p>}
          </div>
        </div>
      )}
    </>
  );
}
