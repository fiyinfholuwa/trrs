"use client";
import Link from "next/link";
import { useState } from "react";
import { api, canRun, Profile } from "@/lib/api";
import { fmtInt } from "@/lib/format";
import { Badge, ErrorBox, Modal, PageHead, useApi, SkeletonRows } from "@/components/ui";
import { DatasetForm, EngineForm, RuntimeForm } from "@/components/forms";
import { useUser } from "@/components/Shell";

export default function Profiles() {
  const user = useUser();
  const { data: profiles, reload } = useApi<Profile[]>("/profiles");
  const { data: meta } = useApi<any>("/meta");
  const [draft, setDraft] = useState<(Profile["profile"] & { existing: boolean }) | null>(null);
  const [err, setErr] = useState<string | null>(null);

  function copy(p: Profile, asNew: boolean) {
    setErr(null);
    setDraft({ ...structuredClone(p.profile), name: asNew ? `${p.name}_copy` : p.name, description: p.description, existing: !asNew });
  }
  async function save() {
    if (!draft) return;
    setErr(null);
    try {
      const body = { name: draft.name, description: draft.description, dataset: draft.dataset, runtime: draft.runtime, engine: draft.engine };
      if (draft.existing) await api(`/profiles/${draft.name}`, { method: "PUT", body });
      else await api("/profiles", { method: "POST", body });
      setDraft(null); reload();
    } catch (e: any) { setErr(e.message); }
  }
  async function remove(name: string) {
    if (!confirm(`Delete profile ${name}? Datasets already generated from it are kept.`)) return;
    try { await api(`/profiles/${name}`, { method: "DELETE" }); reload(); } catch (e: any) { setErr(e.message); }
  }

  const anomalies = (p: Profile) => 1 - (p.profile.dataset.scenarioMix.Clean ?? 0) / Object.values(p.profile.dataset.scenarioMix).reduce((a, b) => a + b, 0);
  return (
    <>
      <PageHead title="Test profiles" sub="Named sets of conditions. A profile fixes how a dataset is generated and the runtime conditions its runs default to.">
        {canRun(user) && profiles?.[0] && <button className="primary" onClick={() => copy(profiles.find((p) => p.name === "baseline") ?? profiles[0], true)}>New profile</button>}
      </PageHead>
      {!draft && <ErrorBox error={err} />}
      {draft && (
        <Modal size="xl" title={draft.existing ? `Edit ${draft.name}` : "New custom profile"} onClose={() => setDraft(null)}
          sub={draft.existing ? "Changes apply to datasets generated from now on." : "Starts as a copy; change only what you want to test."}
          footer={<><button onClick={() => setDraft(null)}>Cancel</button><button className="primary" onClick={save}>Save profile</button></>}>
          <ErrorBox error={err} />
          <div className="form-grid">
            <label className="field"><span>Name</span><input value={draft.name} disabled={draft.existing} onChange={(e) => setDraft({ ...draft, name: e.target.value })} /><small>Letters, digits, _ or -</small></label>
            <label className="field" style={{ gridColumn: "span 3" }}><span>Description</span><input value={draft.description} onChange={(e) => setDraft({ ...draft, description: e.target.value })} /></label>
          </div>
          <DatasetForm value={draft.dataset} onChange={(d) => setDraft({ ...draft, dataset: d })} delayProfiles={meta?.delayProfiles} />
          <RuntimeForm value={draft.runtime} onChange={(r) => setDraft({ ...draft, runtime: r })} />
          <EngineForm value={draft.engine} onChange={(e) => setDraft({ ...draft, engine: e })} />
        </Modal>
      )}
      <div className="card tight white">
        <div className="table-wrap"><table>
          <thead><tr><th>Name</th><th>Description</th><th className="num">Default volume</th><th className="num">Anomalies</th><th className="num">Timeouts</th><th className="num">Ref. noise</th><th>Delays</th><th></th></tr></thead>
          <tbody>{!profiles && <SkeletonRows rows={8} cols={8} />}{profiles?.map((p) => (
            <tr key={p.name}>
              <td><b>{p.name}</b> {p.isBuiltin ? <Badge value="built-in" kind="info" /> : <Badge value="custom" />}</td>
              <td className="small">{p.description}</td>
              <td className="num">{fmtInt(p.profile.dataset.volume)}</td>
              <td className="num">{(anomalies(p) * 100).toFixed(1)}%</td>
              <td className="num">{(p.profile.runtime.timeoutRate * 100).toFixed(0)}%</td>
              <td className="num">{(p.profile.dataset.referenceNoiseRate * 100).toFixed(1)}%</td>
              <td>{p.profile.dataset.delayProfileName}</td>
              <td className="right" style={{ whiteSpace: "nowrap" }}>
                <Link className="btn small" href="/datasets">Generate</Link>{" "}
                {canRun(user) && <button className="small" onClick={() => copy(p, true)}>Copy</button>}{" "}
                {canRun(user) && !p.isBuiltin && <><button className="small" onClick={() => copy(p, false)}>Edit</button> <button className="small danger" onClick={() => remove(p.name)}>Delete</button></>}
              </td>
            </tr>
          ))}</tbody>
        </table></div>
      </div>
    </>
  );
}
