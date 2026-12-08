"use client";
import { useCallback, useEffect, useRef, useState } from "react";
import { api, Job } from "@/lib/api";

/** Loads data from the API, with reload(). */
export function useApi<T>(path: string | null, deps: unknown[] = []) {
  const [data, setData] = useState<T | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(false);
  const reload = useCallback(async () => {
    if (!path) return;
    setLoading(true);
    try { setData(await api<T>(path)); setError(null); }
    catch (e: any) { setError(e.message); }
    finally { setLoading(false); }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [path, ...deps]);
  useEffect(() => { reload(); }, [reload]);
  return { data, error, loading, reload, setData };
}

/** A small "?" that explains a field or heading on hover or keyboard focus. */
export function HelpTip({ children, label = "More information" }: { children: React.ReactNode; label?: string }) {
  return <span className="tipq" tabIndex={0} role="button" aria-label={label}>?<span className="tipq-body" role="tooltip">{children}</span></span>;
}

export function PageHead({ title, sub, children }: { title: string; sub?: React.ReactNode; children?: React.ReactNode }) {
  return (
    <div className="page-head">
      <div><h1>{title}</h1>{sub && <div className="sub">{sub}</div>}</div>
      {children && <div className="row">{children}</div>}
    </div>
  );
}

export function Stat({ label, value, hint }: { label: string; value: React.ReactNode; hint?: React.ReactNode }) {
  return <div className="stat"><div className="label">{label}</div><div className="value">{value}</div>{hint && <div className="hint">{hint}</div>}</div>;
}

export function ErrorBox({ error }: { error: string | null | undefined }) {
  return error ? <div className="alert error" role="alert">{error}</div> : null;
}

const STATUS: Record<string, string> = {
  ready: "good", done: "good", Resolved: "good", Success: "good",
  running: "info", generating: "info", queued: "warning", Pending: "warning", Open: "warning", deleting: "warning",
  failed: "critical", Failed: "critical", Reversed: "serious", High: "serious", Medium: "warning",
};
/** Status badge: always a dot plus a text label, never colour alone. */
export function Badge({ value, kind }: { value: string | null | undefined; kind?: string }) {
  if (!value) return <span className="muted">–</span>;
  return <span className={`badge ${kind ?? STATUS[value] ?? ""}`}><span className="dot" />{value}</span>;
}

export function Pager({ page, pageSize, total, onPage }: { page: number; pageSize: number; total: number; onPage: (p: number) => void }) {
  const pages = Math.max(1, Math.ceil(total / pageSize));
  return (
    <div className="pager">
      <span className="muted small">{total.toLocaleString("en-GB")} rows · page {page} of {pages.toLocaleString("en-GB")}</span>
      <button className="small" disabled={page <= 1} onClick={() => onPage(page - 1)}>Previous</button>
      <button className="small" disabled={page >= pages} onClick={() => onPage(page + 1)}>Next</button>
    </div>
  );
}

/** Polls a background job and shows its progress; calls onDone once it finishes. */
export function JobProgress({ jobId, onDone }: { jobId: string; onDone?: (job: Job) => void }) {
  const [job, setJob] = useState<Job | null>(null);
  const done = useRef(false);
  useEffect(() => {
    done.current = false;
    let timer: ReturnType<typeof setTimeout>;
    const tick = async () => {
      try {
        const j = await api<Job>(`/jobs/${jobId}`);
        setJob(j);
        if (j.status === "done" || j.status === "failed") { if (!done.current) { done.current = true; onDone?.(j); } return; }
      } catch { /* keep polling */ }
      timer = setTimeout(tick, 1500);
    };
    tick();
    return () => clearTimeout(timer);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [jobId]);
  if (!job) return <div className="muted small">Starting…</div>;
  return (
    <div style={{ margin: "8px 0" }}>
      <div className="row small" style={{ justifyContent: "space-between", marginBottom: 4 }}>
        <span><Badge value={job.status} /> {job.title}</span>
        <span className="muted">{Math.round(job.progress * 100)}%</span>
      </div>
      <div className="progress"><div style={{ width: `${job.progress * 100}%` }} /></div>
      {job.message && <div className={job.status === "failed" ? "small" : "muted small"} style={{ marginTop: 4, color: job.status === "failed" ? "var(--critical)" : undefined }}>{job.message}</div>}
    </div>
  );
}

/** Dialog over the page. size: md (forms), lg, xl (large editors). Esc or the backdrop closes it. */
export function Modal({ title, sub, onClose, children, footer, size = "md" }: {
  title: string; sub?: React.ReactNode; onClose: () => void; children: React.ReactNode; footer?: React.ReactNode; size?: "md" | "lg" | "xl";
}) {
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => { if (e.key === "Escape") onClose(); };
    window.addEventListener("keydown", onKey);
    const prev = document.body.style.overflow; document.body.style.overflow = "hidden";
    return () => { window.removeEventListener("keydown", onKey); document.body.style.overflow = prev; };
  }, [onClose]);
  return (
    <div className="modal-back" onMouseDown={(e) => { if (e.target === e.currentTarget) onClose(); }}>
      <div className={`modal ${size}`} role="dialog" aria-modal="true" aria-label={title}>
        <div className="modal-head">
          <div><h2>{title}</h2>{sub && <div className="muted small">{sub}</div>}</div>
          <button className="icon-btn" aria-label="Close" onClick={onClose}>
            <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth={1.8} strokeLinecap="round"><path d="M18 6 6 18M6 6l12 12" /></svg>
          </button>
        </div>
        <div className="modal-body">{children}</div>
        {footer && <div className="modal-foot">{footer}</div>}
      </div>
    </div>
  );
}

export function NumField({ label, value, onChange, step = 1, min, max, hint, help }: {
  label: string; value: number; onChange: (v: number) => void; step?: number; min?: number; max?: number; hint?: string; help?: React.ReactNode;
}) {
  return (
    <label className="field"><span>{label}{help && <HelpTip>{help}</HelpTip>}</span>
      <input type="number" value={Number.isFinite(value) ? value : ""} step={step} min={min} max={max}
        onChange={(e) => onChange(e.target.value === "" ? NaN : Number(e.target.value))} />
      {hint && <small>{hint}</small>}
    </label>
  );
}

/** Reads a query-string value on the client (avoids a Suspense boundary for useSearchParams). */
export function useQueryParam(name: string): [string | null, boolean] {
  const [v, setV] = useState<string | null>(null);
  const [ready, setReady] = useState(false);
  useEffect(() => { setV(new URLSearchParams(window.location.search).get(name)); setReady(true); }, [name]);
  return [v, ready];
}

// ---------------- skeleton loading states ----------------

/** Grey shimmering placeholder block. */
export function Skeleton({ w = "100%", h = 12, r = 6, style }: { w?: number | string; h?: number | string; r?: number; style?: React.CSSProperties }) {
  return <span className="sk" style={{ width: w, height: h, borderRadius: r, ...style }} aria-hidden />;
}

const SK_WIDTHS = ["70%", "45%", "85%", "55%", "60%", "40%", "75%", "50%"];

/** Placeholder table rows, for use inside <tbody> while a list loads. */
export function SkeletonRows({ rows = 6, cols }: { rows?: number; cols: number }) {
  return (
    <>
      {Array.from({ length: rows }, (_, i) => (
        <tr key={i} className="sk-row" aria-hidden>
          {Array.from({ length: cols }, (_, j) => <td key={j}><Skeleton w={SK_WIDTHS[(i + j) % SK_WIDTHS.length]} /></td>)}
        </tr>
      ))}
    </>
  );
}

/** Row of four stat-tile placeholders. */
export function SkeletonStats({ count = 4 }: { count?: number }) {
  return (
    <div className="grid g4" style={{ marginBottom: 18 }} aria-hidden>
      {Array.from({ length: count }, (_, i) => (
        <div className="stat" key={i}><Skeleton w="55%" h={12} /><Skeleton w="40%" h={26} style={{ marginTop: 12 }} /><Skeleton w="65%" h={10} style={{ marginTop: 10 }} /></div>
      ))}
    </div>
  );
}

/** A card holding a placeholder table. */
export function SkeletonTable({ rows = 6, cols = 6, title = true }: { rows?: number; cols?: number; title?: boolean }) {
  return (
    <div className="card tight" aria-hidden>
      {title && <div className="card-head"><Skeleton w={140} h={14} /></div>}
      <table><thead><tr>{Array.from({ length: cols }, (_, j) => <th key={j}><Skeleton w="60%" h={10} /></th>)}</tr></thead>
        <tbody><SkeletonRows rows={rows} cols={cols} /></tbody></table>
    </div>
  );
}

/** A card with a heading and a few lines, for detail panels and charts. */
export function SkeletonCard({ lines = 5, height }: { lines?: number; height?: number }) {
  return (
    <div className="card" aria-hidden>
      <Skeleton w={160} h={14} style={{ marginBottom: 18 }} />
      {height ? <Skeleton h={height} r={10} /> : Array.from({ length: lines }, (_, i) => <Skeleton key={i} w={SK_WIDTHS[i % SK_WIDTHS.length]} style={{ marginBottom: 12 }} />)}
    </div>
  );
}

/** Whole-page placeholder: heading, optional stat tiles, then cards or a table. */
export function PageSkeleton({ stats = false, layout = "table" }: { stats?: boolean; layout?: "table" | "detail" | "dashboard" }) {
  return (
    <div role="status" aria-label="Loading">
      <div className="page-head"><div style={{ width: "100%" }}><Skeleton w={220} h={24} /><Skeleton w="45%" h={12} style={{ marginTop: 12 }} /></div></div>
      {stats && <SkeletonStats />}
      {layout === "table" && <SkeletonTable rows={8} cols={7} />}
      {layout === "detail" && <div className="grid g2"><SkeletonCard lines={6} /><SkeletonCard height={220} /></div>}
      {layout === "dashboard" && <div className="grid g2"><SkeletonCard lines={9} /><div><SkeletonCard lines={4} /><SkeletonCard height={180} /></div></div>}
    </div>
  );
}
