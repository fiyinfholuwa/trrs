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
