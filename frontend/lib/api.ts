// Thin client for the TRRS .NET API. Requests go to /api/*, which next.config.mjs forwards to the backend.

export type User = { id: number; username: string; fullName: string; role: "admin" | "analyst" | "viewer" };

const TOKEN_KEY = "trrs.token";
const USER_KEY = "trrs.user";

export function getToken(): string | null {
  try { return localStorage.getItem(TOKEN_KEY); } catch { return null; }
}
export function getUser(): User | null {
  try { const s = localStorage.getItem(USER_KEY); return s ? (JSON.parse(s) as User) : null; } catch { return null; }
}
export function setSession(token: string, user: User) {
  try { localStorage.setItem(TOKEN_KEY, token); localStorage.setItem(USER_KEY, JSON.stringify(user)); } catch { /* storage unavailable */ }
}
export function clearSession() {
  try { localStorage.removeItem(TOKEN_KEY); localStorage.removeItem(USER_KEY); } catch { /* ignore */ }
}

export class ApiError extends Error {
  constructor(public status: number, message: string) { super(message); }
}

export async function api<T = any>(path: string, init: { method?: string; body?: unknown } = {}): Promise<T> {
  const headers: Record<string, string> = {};
  const token = getToken();
  if (token) headers["Authorization"] = `Bearer ${token}`;
  if (init.body !== undefined) headers["Content-Type"] = "application/json";
  const res = await fetch(`/api${path}`, {
    method: init.method ?? "GET",
    headers,
    body: init.body === undefined ? undefined : JSON.stringify(init.body),
  });
  if (res.status === 401 && !path.startsWith("/auth/login")) {
    clearSession();
    if (typeof window !== "undefined" && !window.location.pathname.startsWith("/login")) window.location.href = "/login";
    throw new ApiError(401, "Your session has ended. Please sign in again.");
  }
  if (res.status === 204) return undefined as T;
  const text = await res.text();
  const data = text ? JSON.parse(text) : undefined;
  if (!res.ok) throw new ApiError(res.status, data?.error ?? `Request failed (${res.status})`);
  return data as T;
}

/** Uploads go straight to the API when NEXT_PUBLIC_API_URL is set (e.g. https://trrs-api.onrender.com), because hosting
 *  proxies such as Vercel's cap request size. The API must list this site in Trrs:CorsOrigins. */
const UPLOAD_BASE = (process.env.NEXT_PUBLIC_API_URL ?? "").replace(/\/+$/, "") + "/api";

/** Sends multipart form data (file uploads). The browser sets the multipart Content-Type itself. */
export async function apiUpload<T = any>(path: string, form: FormData, onProgress?: (fraction: number) => void): Promise<T> {
  return new Promise<T>((resolve, reject) => {
    const xhr = new XMLHttpRequest();
    xhr.open("POST", `${UPLOAD_BASE}${path}`);
    const token = getToken();
    if (token) xhr.setRequestHeader("Authorization", `Bearer ${token}`);
    xhr.upload.onprogress = (e) => { if (e.lengthComputable) onProgress?.(e.loaded / e.total); };
    xhr.onerror = () => reject(new ApiError(0, "Upload failed: the server could not be reached"));
    xhr.onload = () => {
      let data: any; try { data = xhr.responseText ? JSON.parse(xhr.responseText) : undefined; } catch { data = undefined; }
      if (xhr.status === 401) { clearSession(); window.location.href = "/login"; return reject(new ApiError(401, "Your session has ended. Please sign in again.")); }
      if (xhr.status >= 400) return reject(new ApiError(xhr.status, data?.error ?? (xhr.status === 413 ? "The files are too large to upload" : `Upload failed (${xhr.status})`)));
      resolve(data as T);
    };
    xhr.send(form);
  });
}

/** Downloads a file from the API with the session token and saves it under the server's file name. */
export async function apiDownload(path: string, fallbackName: string) {
  const token = getToken();
  const res = await fetch(`/api${path}`, { headers: token ? { Authorization: `Bearer ${token}` } : {} });
  if (!res.ok) {
    const t = await res.text();
    let msg = `Download failed (${res.status})`; try { msg = JSON.parse(t).error ?? msg; } catch { /* not JSON */ }
    throw new ApiError(res.status, msg);
  }
  const name = /filename="?([^";]+)"?/.exec(res.headers.get("Content-Disposition") ?? "")?.[1] ?? fallbackName;
  const url = URL.createObjectURL(await res.blob());
  const a = document.createElement("a"); a.href = url; a.download = name; document.body.appendChild(a); a.click(); a.remove();
  setTimeout(() => URL.revokeObjectURL(url), 1000);
}

export const canRun = (u: User | null) => u?.role === "admin" || u?.role === "analyst";
export const isAdmin = (u: User | null) => u?.role === "admin";

// ---- Shared types (subset of what the API returns) ----
export type EngineSettings = {
  maxRequeries: number; firstRequeryAfterMinutes: number; requeryIntervalMinutes: number; requeryBackoff: number;
  escalateAfterMinutes: number; failedConfirmations: number; failedConfirmWindowMinutes: number; normaliseReferences: boolean;
  feeAwareMatching: boolean; amountToleranceKobo: number;
};
export type RuntimeConditions = {
  seed: number; timeoutRate: number; duplicateTickRate: number; lostAckRate: number;
  tickMinutes: number; horizonHours: number; reconHourNextDay: number; partnerDelayFactor: number;
  gatewayTimeoutFactors: Record<string, number>; gatewayDelayFactors: Record<string, number>;
};
export type DelayBucket = { share: number; minMinutes: number; maxMinutes: number };
export type GatewayProfile = {
  channel: string; name: string; referenceField: string; settlesNet: boolean; feePercent: number; feeFlatKobo: number;
  feeCapKobo: number; feeRoundedToNaira: boolean; lateSettlementShare: number; referenceNoiseRate: number | null;
};
export type DatasetConditions = {
  volume: number; seed: number; businessDay?: string | null; days?: number; scenarioMix: Record<string, number>; transientFailShare: number;
  transientMinMinutes: number; transientMaxMinutes: number; referenceNoiseRate: number; mismatchAmountShare: number;
  channelWeights: number[]; delayProfile: DelayBucket[]; delayProfileName: string; gateways: GatewayProfile[];
};
export type Profile = {
  id: number; name: string; description: string; isBuiltin: boolean;
  profile: { name: string; description: string; dataset: DatasetConditions; runtime: RuntimeConditions; engine: EngineSettings };
};
export type Job = { id: string; kind: string; title: string; status: "queued" | "running" | "done" | "failed"; progress: number; message: string | null; refId: number | null; createdAt: string; finishedAt: string | null };
export type Dataset = {
  id: number; name: string; profileName: string; volume: number; seed: number; status: string; txCount: number; partnerCount: number;
  scenarioCounts: Record<string, number> | null; generateMs: number | null; writeMs: number | null; error: string | null;
  createdBy: string; createdAt: string; runCount: number; businessDay: string | null; days: number;
};
export type Run = {
  id: number; datasetId: number; datasetName: string; profileName: string; volume: number; sweepId: number | null; label: string; status: string;
  rsr: number | null; reconF1: number | null; reconPrecision: number | null; reconRecall: number | null; exceptionPrecision: number | null;
  prmi: number | null; mtrtMinutes: number | null; wrongReversals: number | null; exceptionsRaised: number | null; statusQueries: number | null;
  loadMs: number | null; simMs: number | null; persistMs: number | null; persisted: boolean; error: string | null; createdBy: string; createdAt: string; finishedAt: string | null;
  engine?: EngineSettings; runtime?: RuntimeConditions; metrics?: any; reconciliation?: any; sweepValues?: any;
};

export const METRICS: { key: string; label: string; unit: string; higherIsBetter: boolean; help: string }[] = [
  { key: "rsr", label: "Recovery success rate", unit: "%", higherIsBetter: true, help: "Share of recoverable transactions resolved correctly without a person" },
  { key: "reconF1", label: "Reconciliation F1", unit: "%", higherIsBetter: true, help: "Balance of precision and recall of discrepancy detection" },
  { key: "reconPrecision", label: "Recon precision", unit: "%", higherIsBetter: true, help: "Flagged records that were real discrepancies" },
  { key: "reconRecall", label: "Recon recall", unit: "%", higherIsBetter: true, help: "Real discrepancies that were flagged" },
  { key: "exceptionPrecision", label: "Exception precision", unit: "%", higherIsBetter: true, help: "Exceptions that genuinely needed a person" },
  { key: "prmi", label: "Reduction in manual effort", unit: "%", higherIsBetter: true, help: "Anomalies handled without opening an exception" },
  { key: "mtrtMinutes", label: "Mean time to resolve", unit: "min", higherIsBetter: false, help: "Detection to automatic resolution" },
  { key: "wrongReversals", label: "Wrong reversals", unit: "", higherIsBetter: false, help: "Reversals of transactions that had succeeded" },
  { key: "manualCases", label: "Manual cases", unit: "", higherIsBetter: false, help: "Exceptions plus anomalies left unresolved: the real work for people" },
  { key: "exceptionsRaised", label: "Exceptions raised", unit: "", higherIsBetter: false, help: "Cases sent to the manual queue" },
  { key: "statusQueries", label: "Status queries", unit: "", higherIsBetter: false, help: "Calls made to the partner gateway" },
];
