"use client";
import { useEffect, useState } from "react";
import { api, EngineSettings, isAdmin } from "@/lib/api";
import { fmtDate } from "@/lib/format";
import { Badge, ErrorBox, Modal, PageHead, useApi, SkeletonRows } from "@/components/ui";
import { EngineForm } from "@/components/forms";
import { useUser } from "@/components/Shell";

type RuleRow = { code: string; name: string; priority: number; conditions: { fact: string; op: string; value: any }[]; action: string; isActive: boolean; updatedAt: string; updatedBy: string };

export default function Rules() {
  const user = useUser();
  const admin = isAdmin(user);
  const { data: rules, reload } = useApi<RuleRow[]>("/rules");
  const { data: meta } = useApi<any>("/meta");
  const [settings, setSettings] = useState<EngineSettings | null>(null);
  const [edit, setEdit] = useState<RuleRow | null>(null);
  const [isNew, setIsNew] = useState(false);
  const [condText, setCondText] = useState("");
  const [err, setErr] = useState<string | null>(null);
  const [ok, setOk] = useState<string | null>(null);
  const [settingsOpen, setSettingsOpen] = useState(false);
  useEffect(() => { api<EngineSettings>("/settings").then(setSettings).catch((e) => setErr(e.message)); }, []);

  function open(r: RuleRow | null) {
    const rule = r ?? { code: "R9", name: "", priority: 60, conditions: [{ fact: "is_open", op: "eq", value: true }], action: "ESCALATE_UNKNOWN", isActive: true, updatedAt: "", updatedBy: "" };
    setIsNew(!r); setEdit(structuredClone(rule)); setCondText(JSON.stringify(rule.conditions, null, 2));
  }
  async function save() {
    if (!edit) return;
    setErr(null);
    try {
      const conditions = JSON.parse(condText);
      const body = { ...edit, conditions };
      if (isNew) await api("/rules", { method: "POST", body });
      else await api(`/rules/${edit.code}`, { method: "PUT", body });
      setEdit(null); setOk(`Rule ${edit.code} saved. New runs use it; finished runs keep the rules they ran with.`); reload();
    } catch (e: any) { setErr(e instanceof SyntaxError ? "Conditions are not valid JSON" : e.message); }
  }
  async function toggle(r: RuleRow) {
    try { await api(`/rules/${r.code}`, { method: "PUT", body: { ...r, isActive: !r.isActive } }); reload(); } catch (e: any) { setErr(e.message); }
  }
  async function saveSettings() {
    try { await api("/settings", { method: "PUT", body: settings }); setErr(null); setOk("Engine settings saved. They are the default for new runs."); return true; } catch (e: any) { setErr(e.message); return false; }
  }
  async function reset() {
    if (!confirm("Replace all rules with the default R1–R4?")) return;
    try { await api("/rules/reset", { method: "POST" }); reload(); setOk("Rules reset to R1–R4."); } catch (e: any) { setErr(e.message); }
  }

  const settingValue = (token: string) => {
    if (!settings) return "?";
    const key = token.charAt(0).toLowerCase() + token.slice(1);
    if (key === "effectiveConfirmWindowMinutes") return String(settings.failedConfirmations > 1 ? settings.failedConfirmWindowMinutes : 0);
    return String((settings as any)[key] ?? "?");
  };
  const fmtVal = (v: any) => (typeof v === "string" && v.startsWith("$") ? <span className="badge info">{v.slice(1)} = {settingValue(v.slice(1))}</span> : JSON.stringify(v));

  return (
    <>
      <PageHead title="Rules & settings" sub="First-match rule engine: the active rule with the lowest priority number whose conditions all hold is fired.">
        {admin && <button className="danger" onClick={reset}>Reset to defaults</button>}
        <button onClick={() => setSettingsOpen(true)}>Engine settings</button>
        {admin && <button className="primary" onClick={() => open(null)}>Add rule</button>}
      </PageHead>
      <ErrorBox error={err} />
      {ok && <div className="alert ok">{ok}</div>}
      {!admin && <div className="alert note">Only administrators can change rules and settings.</div>}
      <div className="card tight white">
        <div className="table-wrap"><table>
          <thead><tr><th>Priority</th><th>Code</th><th>Name</th><th>Conditions (all must hold)</th><th>Action</th><th>Active</th><th>Updated</th><th></th></tr></thead>
          <tbody>{!rules && <SkeletonRows rows={4} cols={8} />}{rules?.map((r) => (
            <tr key={r.code}>
              <td className="num">{r.priority}</td><td><b>{r.code}</b></td><td>{r.name}</td>
              <td className="small">{r.conditions.map((c, i) => <div key={i}><span className="mono">{c.fact}</span> {c.op} {fmtVal(c.value)}</div>)}</td>
              <td className="mono">{r.action}</td>
              <td><Badge value={r.isActive ? "active" : "inactive"} kind={r.isActive ? "good" : ""} /></td>
              <td className="small">{fmtDate(r.updatedAt)}<div className="muted">{r.updatedBy}</div></td>
              <td>{admin && <><button className="small" onClick={() => open(r)}>Edit</button> <button className="small" onClick={() => toggle(r)}>{r.isActive ? "Disable" : "Enable"}</button></>}</td>
            </tr>
          ))}</tbody>
        </table></div>
        <div className="small muted" style={{ padding: "8px 14px" }}>Reconciliation rules R5–R8 (match, missing, orphan, mismatch) run in the nightly reconciliation service and are not edited here.</div>
      </div>
      {settingsOpen && settings && (
        <Modal size="lg" title="Engine settings" onClose={() => setSettingsOpen(false)}
          sub={<>Values written as <span className="mono">$Name</span> in a rule condition are read from these settings when a run starts.</>}
          footer={admin ? <><button onClick={() => setSettingsOpen(false)}>Cancel</button><button className="primary" onClick={async () => { if (await saveSettings()) setSettingsOpen(false); }}>Save settings</button></> : undefined}>
          <ErrorBox error={err} />
          <EngineForm value={settings} onChange={setSettings} disabled={!admin} />
        </Modal>
      )}
      {edit && (
        <Modal size="lg" title={isNew ? "Add rule" : `Edit ${edit.code}`} onClose={() => setEdit(null)}
          sub="Rules are checked in priority order (lowest number first); the first active rule whose conditions all hold fires."
          footer={<><button onClick={() => setEdit(null)}>Cancel</button><button className="primary" onClick={save}>Save rule</button></>}>
          <ErrorBox error={err} />
          <div className="form-grid">
            <label className="field"><span>Code</span><input value={edit.code} disabled={!isNew} onChange={(e) => setEdit({ ...edit, code: e.target.value })} /></label>
            <label className="field"><span>Priority</span><input type="number" value={edit.priority} onChange={(e) => setEdit({ ...edit, priority: Number(e.target.value) })} /></label>
            <label className="field"><span>Action</span><select value={edit.action} onChange={(e) => setEdit({ ...edit, action: e.target.value })}>{meta?.actions.map((a: string) => <option key={a}>{a}</option>)}</select></label>
          </div>
          <label className="field"><span>Name</span><input value={edit.name} onChange={(e) => setEdit({ ...edit, name: e.target.value })} /></label>
          <label className="field"><span>Conditions (JSON)</span><textarea rows={10} value={condText} onChange={(e) => setCondText(e.target.value)} />
            <small>Facts: {meta?.facts.join(", ")}. Operators: {meta?.operators.join(", ")}. Values may be $Setting tokens.</small></label>
          <label className="small" style={{ display: "block" }}><input type="checkbox" checked={edit.isActive} onChange={(e) => setEdit({ ...edit, isActive: e.target.checked })} />Active</label>
        </Modal>
      )}
    </>
  );
}
