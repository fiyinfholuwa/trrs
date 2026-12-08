"use client";
import { Bar, BarChart, CartesianGrid, Cell, ErrorBar, Line, LineChart, ResponsiveContainer, Tooltip, XAxis, YAxis } from "recharts";
import { fmtMetric } from "@/lib/format";

// Categorical slots in fixed order (validated reference palette, light mode). Never cycled: >8 series fold into small multiples.
export const SERIES = ["#2a78d6", "#eb6834", "#1baf7a", "#eda100", "#e87ba4", "#008300", "#6250d6", "#e34948"];
/** Short axis ticks: no units on the time axis (the card title names it), compact thousands. */
const tick = (metric: string) => (v: number) =>
  metric === "mtrtMinutes" ? String(Math.round(v)) : ["wrongReversals", "exceptionsRaised", "statusQueries", "manualCases"].includes(metric)
    ? (Math.abs(v) >= 1000 ? `${Math.round(v / 1000)}k` : String(v)) : `${Math.round(v)}%`;
const AXIS = { stroke: "#c9c6bc", tick: { fill: "#52514e", fontSize: 11.5 }, tickLine: false };

function Tip({ active, payload, label, metric, title }: any) {
  if (!active || !payload?.length) return null;
  return (
    <div className="tip">
      <div className="tip-title">{title ? title(label, payload) : label}</div>
      {payload.map((p: any) => (
        <div className="tip-row" key={p.dataKey}>
          <span><i style={{ background: p.color ?? p.payload?.fill }} />{p.name}</span>
          <b>{fmtMetric(metric, p.value)}</b>
        </div>
      ))}
    </div>
  );
}

export function Legend({ items }: { items: { name: string; color: string }[] }) {
  if (items.length < 2) return null;
  return <div className="chart-legend">{items.map((i) => <span key={i.name}><i style={{ background: i.color }} />{i.name}</span>)}</div>;
}

/** One metric across a swept parameter. One line per value of the second parameter (or a single line). */
export function SweepLineChart({ rows, xKey, series, metric, height = 240 }: {
  rows: Record<string, any>[]; xKey: string; series: { key: string; name: string }[]; metric: string; height?: number;
}) {
  const shown = series.slice(0, SERIES.length);
  return (
    <div>
      <Legend items={shown.map((s, i) => ({ name: s.name, color: SERIES[i] }))} />
      <ResponsiveContainer width="100%" height={height}>
        <LineChart data={rows} margin={{ top: 8, right: 16, bottom: 4, left: 0 }}>
          <CartesianGrid stroke="#e6e4de" vertical={false} />
          <XAxis dataKey={xKey} {...AXIS} />
          <YAxis {...AXIS} axisLine={false} width={56} tickFormatter={tick(metric)} />
          <Tooltip content={<Tip metric={metric} />} cursor={{ stroke: "#7c7a74", strokeDasharray: "3 3" }} />
          {shown.map((s, i) => (
            <Line key={s.key} type="linear" dataKey={s.key} name={s.name} stroke={SERIES[i]} strokeWidth={2}
              dot={{ r: 4, strokeWidth: 2, stroke: "#fcfcfb", fill: SERIES[i] }} activeDot={{ r: 6, stroke: "#fcfcfb", strokeWidth: 2 }}
              connectNulls isAnimationActive={false} />
          ))}
        </LineChart>
      </ResponsiveContainer>
    </div>
  );
}

/** A single metric for several runs: one series, so no legend; the card title names it. */
export function MetricBars({ rows, metric, height = 220, sdKey }: { rows: { name: string; value: number | null; sd?: number }[]; metric: string; height?: number; sdKey?: boolean }) {
  // Angle the category labels when they would not fit side by side.
  const tilt = rows.length > 6 || rows.reduce((n, r) => n + r.name.length, 0) > 54;
  return (
    <ResponsiveContainer width="100%" height={height + (tilt ? 40 : 0)}>
      <BarChart data={rows} margin={{ top: 8, right: 12, bottom: 4, left: 0 }} barCategoryGap="28%">
        <CartesianGrid stroke="#e6e4de" vertical={false} />
        <XAxis dataKey="name" {...AXIS} interval={0} tick={{ fill: "#52514e", fontSize: 11 }} height={tilt ? 78 : 30}
          angle={tilt ? -30 : 0} textAnchor={tilt ? "end" : "middle"} />
        <YAxis {...AXIS} axisLine={false} width={56} tickFormatter={tick(metric)} />
        <Tooltip content={<Tip metric={metric} />} cursor={{ fill: "rgba(0,0,0,0.04)" }} />
        <Bar dataKey="value" name="Value" fill={SERIES[0]} radius={[4, 4, 0, 0]} maxBarSize={44} isAnimationActive={false}>
          {sdKey && <ErrorBar dataKey="sd" width={6} stroke="#52514e" strokeWidth={1.5} />}
        </Bar>
      </BarChart>
    </ResponsiveContainer>
  );
}

/** Horizontal counts (e.g. scenario mix). Single series. */
export function CountBars({ rows, height }: { rows: { name: string; count: number }[]; height?: number }) {
  return (
    <ResponsiveContainer width="100%" height={height ?? Math.max(120, rows.length * 30 + 20)}>
      <BarChart data={rows} layout="vertical" margin={{ top: 0, right: 40, bottom: 0, left: 8 }} barCategoryGap={6}>
        <XAxis type="number" hide />
        <YAxis type="category" dataKey="name" width={150} {...AXIS} axisLine={false} />
        <Tooltip content={<Tip metric="statusQueries" />} cursor={{ fill: "rgba(0,0,0,0.04)" }} />
        <Bar dataKey="count" name="Records" fill={SERIES[0]} radius={[0, 4, 4, 0]} isAnimationActive={false}
          label={{ position: "right", fill: "#52514e", fontSize: 11, formatter: (v: number) => v.toLocaleString("en-GB") }}>
          {rows.map((_, i) => <Cell key={i} fill={SERIES[0]} />)}
        </Bar>
      </BarChart>
    </ResponsiveContainer>
  );
}
