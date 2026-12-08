"use client";
import { DatasetConditions, EngineSettings, GatewayProfile, RuntimeConditions } from "@/lib/api";

const CHANNELS = ["Transfer", "Card", "Pos", "Wallet"];
import { NumField } from "./ui";

export function EngineForm({ value, onChange, disabled }: { value: EngineSettings; onChange: (v: EngineSettings) => void; disabled?: boolean }) {
  const set = (k: keyof EngineSettings) => (v: any) => onChange({ ...value, [k]: v });
  return (
    <fieldset disabled={disabled}>
      <legend>Engine parameters (rules R1–R4)</legend>
      <div className="form-grid">
        <NumField label="Max re-queries" value={value.maxRequeries} onChange={set("maxRequeries")} min={0} max={50} hint="R1 budget before R4 escalates" />
        <NumField label="First re-query after (min)" value={value.firstRequeryAfterMinutes} onChange={set("firstRequeryAfterMinutes")} min={0} />
        <NumField label="Re-query interval (min)" value={value.requeryIntervalMinutes} onChange={set("requeryIntervalMinutes")} min={1} />
        <NumField label="Backoff multiplier" value={value.requeryBackoff} onChange={set("requeryBackoff")} step={0.1} min={1} max={10} />
        <NumField label="Escalate after (min)" value={value.escalateAfterMinutes} onChange={set("escalateAfterMinutes")} min={1} hint="R4 time limit" />
        <NumField label="FAILED confirmations" value={value.failedConfirmations} onChange={set("failedConfirmations")} min={1} max={10} hint="R3 reversal guard" />
        <NumField label="Confirmation window (min)" value={value.failedConfirmWindowMinutes} onChange={set("failedConfirmWindowMinutes")} min={0} />
        <label className="field"><span>Reference normalisation</span>
          <select value={String(value.normaliseReferences)} onChange={(e) => set("normaliseReferences")(e.target.value === "true")}>
            <option value="true">On (trim, strip ', upper-case)</option><option value="false">Off (exact match)</option>
          </select>
        </label>
        <label className="field"><span>Fee-aware matching</span>
          <select value={String(value.feeAwareMatching ?? true)} onChange={(e) => set("feeAwareMatching")(e.target.value === "true")}>
            <option value="true">On (expect gross − agreed fee)</option><option value="false">Off (expect gross amount)</option>
          </select>
        </label>
        <NumField label="Amount tolerance (kobo)" value={value.amountToleranceKobo ?? 0} onChange={set("amountToleranceKobo")} min={0} hint="100 kobo = ₦1; absorbs fee rounding" />
      </div>
    </fieldset>
  );
}

export function RuntimeForm({ value, onChange, disabled }: { value: RuntimeConditions; onChange: (v: RuntimeConditions) => void; disabled?: boolean }) {
  const set = (k: keyof RuntimeConditions) => (v: any) => onChange({ ...value, [k]: v });
  return (
    <fieldset disabled={disabled}>
      <legend>Runtime conditions (gateway &amp; scheduler)</legend>
      <div className="form-grid">
        <NumField label="Status-query timeout rate" value={value.timeoutRate} onChange={set("timeoutRate")} step={0.01} min={0} max={1} hint="0.10 = 10% of TSQ calls time out" />
        <NumField label="Partner delay factor" value={value.partnerDelayFactor ?? 1} onChange={set("partnerDelayFactor")} step={0.25} min={0.1} max={20} hint="1 = as generated, 3 = partner 3× slower" />
        <NumField label="Duplicate tick rate" value={value.duplicateTickRate} onChange={set("duplicateTickRate")} step={0.01} min={0} max={1} hint="Overlapping scheduler workers" />
        <NumField label="Lost-ack rate" value={value.lostAckRate} onChange={set("lostAckRate")} step={0.01} min={0} max={1} hint="Reversal retried after a lost reply" />
        <NumField label="Run seed" value={value.seed} onChange={set("seed")} />
        <NumField label="Tick (min)" value={value.tickMinutes} onChange={set("tickMinutes")} min={1} max={60} />
        <NumField label="Horizon (hours)" value={value.horizonHours} onChange={set("horizonHours")} min={26} max={240} />
      </div>
      <div className="table-wrap" style={{ marginBottom: 10 }}>
        <table>
          <thead><tr><th>Per-gateway multiplier</th>{CHANNELS.map((c) => <th key={c} className="num">{c}</th>)}</tr></thead>
          <tbody>
            {(["gatewayTimeoutFactors", "gatewayDelayFactors"] as const).map((k) => (
              <tr key={k}><td className="small">{k === "gatewayTimeoutFactors" ? "× timeout rate" : "× partner delay"}</td>
                {CHANNELS.map((c) => (
                  <td key={c}><input type="number" step={0.25} min={0} style={{ width: 80 }} value={value[k]?.[c] ?? 1}
                    onChange={(e) => onChange({ ...value, [k]: { ...(value[k] ?? {}), [c]: Number(e.target.value) } })} /></td>
                ))}</tr>
            ))}
          </tbody>
        </table>
      </div>
    </fieldset>
  );
}

const SCENARIO_HELP: Record<string, string> = {
  Clean: "Succeeded and settled normally",
  PendingThenSuccess: "Pending, partner later confirms success",
  DebitedFailed: "Customer debited, partner failed: needs reversal",
  MissingSettledLate: "Success, settles in the T+2 file",
  MissingActuallyFailed: "Marked success, partner actually failed",
  Mismatch: "Amount or status differs from partner",
  NeverConfirmed: "Partner never gives a final answer",
  Orphan: "Partner settled a reference we don't have",
};

export function DatasetForm({ value, onChange, delayProfiles }: {
  value: DatasetConditions; onChange: (v: DatasetConditions) => void; delayProfiles: Record<string, any> | undefined;
}) {
  const set = (k: keyof DatasetConditions) => (v: any) => onChange({ ...value, [k]: v });
  const mixTotal = Object.values(value.scenarioMix).reduce((a, b) => a + (Number(b) || 0), 0);
  const ch = ["Transfer", "Card", "POS", "Wallet"];
  return (
    <>
      <fieldset>
        <legend>Scenario mix (shares are normalised; total now {(mixTotal * 100).toFixed(1)}%)</legend>
        <div className="form-grid">
          {Object.keys(SCENARIO_HELP).map((s) => (
            <NumField key={s} label={s} value={value.scenarioMix[s] ?? 0} step={0.005} min={0} max={1} hint={SCENARIO_HELP[s]}
              onChange={(v) => onChange({ ...value, scenarioMix: { ...value.scenarioMix, [s]: v } })} />
          ))}
        </div>
      </fieldset>
      <fieldset>
        <legend>Data quality and partner behaviour</legend>
        <div className="form-grid">
          <NumField label="Reference noise rate" value={value.referenceNoiseRate} onChange={set("referenceNoiseRate")} step={0.01} min={0} max={1} hint="Partner refs with spaces / ' / lower case" />
          <NumField label="Transient FAILED share" value={value.transientFailShare} onChange={set("transientFailShare")} step={0.05} min={0} max={1} hint="Of PendingThenSuccess" />
          <NumField label="Transient min (min)" value={value.transientMinMinutes} onChange={set("transientMinMinutes")} min={0} />
          <NumField label="Transient max (min)" value={value.transientMaxMinutes} onChange={set("transientMaxMinutes")} min={0} />
          <NumField label="Mismatch: amount share" value={value.mismatchAmountShare} onChange={set("mismatchAmountShare")} step={0.1} min={0} max={1} hint="Rest are status contradictions" />
          <label className="field"><span>Partner delay profile</span>
            <select value={value.delayProfileName} onChange={(e) => onChange({ ...value, delayProfileName: e.target.value, delayProfile: delayProfiles?.[e.target.value] ?? value.delayProfile })}>
              {Object.keys(delayProfiles ?? { normal: 1 }).map((n) => <option key={n} value={n}>{n.replace("_", " ")}</option>)}
            </select>
            <small>{value.delayProfile.map((b) => `${Math.round(b.share * 100)}%: ${b.minMinutes}–${b.maxMinutes} min`).join(" · ")}</small>
          </label>
        </div>
        <GatewayTable value={value.gateways ?? []} onChange={(g) => set("gateways")(g)} />
        <div className="form-grid">
          {ch.map((c, i) => (
            <NumField key={c} label={`${c} weight`} value={value.channelWeights[i] ?? 1} min={0} step={0.5}
              onChange={(v) => { const w = [...value.channelWeights]; w[i] = v; set("channelWeights")(w); }} />
          ))}
        </div>
      </fieldset>
    </>
  );
}

/** Fees and settlement habits of each gateway (fixed in the dataset). */
export function GatewayTable({ value, onChange }: { value: GatewayProfile[]; onChange: (v: GatewayProfile[]) => void }) {
  const rows = CHANNELS.map((c) => value.find((g) => g.channel === c) ?? {
    channel: c, name: c, referenceField: "", settlesNet: false, feePercent: 0, feeFlatKobo: 0, feeCapKobo: 0,
    feeRoundedToNaira: false, lateSettlementShare: 0, referenceNoiseRate: null,
  });
  const upd = (i: number, patch: Partial<GatewayProfile>) => onChange(rows.map((r, j) => (j === i ? { ...r, ...patch } : r)));
  const num = (i: number, k: keyof GatewayProfile, step = 0.001, nullable = false) => (
    <input type="number" step={step} min={0} style={{ width: 86 }} value={(rows[i][k] as number | null) ?? ""}
      placeholder={nullable ? "dataset" : undefined}
      onChange={(e) => upd(i, { [k]: e.target.value === "" && nullable ? null : Number(e.target.value) } as any)} />
  );
  return (
    <div className="table-wrap" style={{ marginBottom: 10 }}>
      <table>
        <thead><tr><th>Gateway</th><th>Name</th><th>Settles net</th><th className="num">Fee %</th><th className="num">Flat (kobo)</th><th className="num">Cap (kobo)</th>
          <th>Fee rounded to ₦</th><th className="num">Late (T+2) share</th><th className="num">Ref. noise</th></tr></thead>
        <tbody>{rows.map((g, i) => (
          <tr key={g.channel}>
            <td>{g.channel}</td>
            <td><input value={g.name} style={{ width: 150 }} onChange={(e) => upd(i, { name: e.target.value })} /></td>
            <td><input type="checkbox" checked={g.settlesNet} onChange={(e) => upd(i, { settlesNet: e.target.checked })} /></td>
            <td>{num(i, "feePercent")}</td><td>{num(i, "feeFlatKobo", 100)}</td><td>{num(i, "feeCapKobo", 100)}</td>
            <td><input type="checkbox" checked={g.feeRoundedToNaira} onChange={(e) => upd(i, { feeRoundedToNaira: e.target.checked })} /></td>
            <td>{num(i, "lateSettlementShare")}</td><td>{num(i, "referenceNoiseRate", 0.005, true)}</td>
          </tr>
        ))}</tbody>
      </table>
      <div className="small muted">Fee % as a fraction (0.015 = 1.5%). Empty noise uses the dataset-wide rate.</div>
    </div>
  );
}
