export const fmtInt = (n: number | null | undefined) => (n == null ? "–" : Math.round(n).toLocaleString("en-GB"));
export const fmtPct = (n: number | null | undefined, d = 1) => (n == null ? "–" : `${n.toFixed(d)}%`);
export const fmtNum = (n: number | null | undefined, d = 1) => (n == null ? "–" : n.toLocaleString("en-GB", { maximumFractionDigits: d, minimumFractionDigits: d }));
export const fmtNaira = (kobo: number | null | undefined) =>
  kobo == null ? "–" : `₦${(kobo / 100).toLocaleString("en-GB", { minimumFractionDigits: 2, maximumFractionDigits: 2 })}`;
export const fmtMs = (ms: number | null | undefined) => (ms == null ? "–" : ms < 1000 ? `${ms} ms` : `${(ms / 1000).toFixed(1)} s`);
export const fmtDate = (s: string | null | undefined) => (s ? s.replace("T", " ").slice(0, 16) : "–");
export const fmtTime = (s: string | null | undefined) => (s ? s.replace("T", " ").slice(5, 16) : "–");

export function fmtMetric(key: string, v: number | null | undefined) {
  if (v == null) return "–";
  if (key === "mtrtMinutes") return `${v.toFixed(1)} min`;
  if (["wrongReversals", "exceptionsRaised", "statusQueries", "manualCases"].includes(key)) return fmtInt(v);
  return fmtPct(v, 2);
}

/** Splits "1, 2, 3" or "0.05 0.2" into numbers (or true/false). */
export function parseValues(s: string): (number | boolean)[] {
  return s.split(/[\s,;]+/).filter(Boolean).map((x) => (x === "true" ? true : x === "false" ? false : Number(x)));
}
