"use client";
import Link from "next/link";
import { useEffect, useState } from "react";
import { api, apiDownload, apiUpload, canRun, Dataset, DatasetConditions, GatewayProfile, Profile, RuntimeConditions } from "@/lib/api";
import { fmtDate, fmtInt, fmtMs } from "@/lib/format";
import { Badge, ErrorBox, HelpTip, JobProgress, Modal, NumField, PageHead, Stat, useApi, SkeletonRows, SkeletonStats } from "@/components/ui";
import { DatasetForm, GatewayTable, RuntimeForm } from "@/components/forms";
import { useUser } from "@/components/Shell";
import { IconDatabase, IconDownload, IconFile, IconUpload } from "@/components/icons";

const VOLUMES = [10_000, 100_000, 500_000, 1_000_000];
const SAMPLE_SIZES = [50, 200, 1000, 10_000];
const today = () => new Date().toLocaleDateString("en-CA"); // yyyy-MM-dd in local time
const addDays = (d: string, n: number) => { const x = new Date(`${d}T00:00:00`); x.setDate(x.getDate() + n); return x.toLocaleDateString("en-CA"); };
/** "2026-12-01" or "2026-12-01 → 2026-12-07" */
const dayRange = (d: string | null | undefined, n = 1) => (!d ? "2026-03-02" : n > 1 ? `${d} → ${addDays(d, n - 1)}` : d);

function DateFields({ day, days, onDay, onDays }: { day: string; days: number; onDay: (v: string) => void; onDays: (v: number) => void }) {
  return (
    <>
      <label className="field"><span>First business day<HelpTip>Transactions are created from this date. Pick any date: today, a past month you want to replay, or a future peak day.</HelpTip></span>
        <input type="date" value={day} onChange={(e) => onDay(e.target.value)} required /></label>
      <NumField label="Number of days" value={days} onChange={onDays} min={1} max={31} hint={days > 1 && day ? `Up to ${addDays(day, days - 1)}` : "1 to 31"}
        help="Transactions are spread evenly over this many consecutive days. Each day is reconciled the next morning against that day's settlement file." />
    </>
  );
}

const TX_COLUMNS: [string, boolean, string][] = [
  ["id", true, "Unique positive whole number per transaction."],
  ["reference", true, "Payment reference, up to 40 characters, unique in the file."],
  ["idempotency_key", false, "32 characters. Leave empty and one is created."],
  ["channel", true, "Transfer, Card, Pos or Wallet."],
  ["amount_kobo", true, "Amount in kobo (₦1 = 100 kobo), positive."],
  ["status", true, "Status in our ledger: Pending, Success, Failed or Reversed."],
  ["debited", false, "true/false: was the customer debited? Default true."],
  ["created_at", true, "When the payment was made, e.g. 2026-12-08 14:05:00. Any dates, spanning up to 31 days."],
  ["truth_scenario", true, "Ground-truth label: Clean, PendingThenSuccess, DebitedFailed, MissingSettledLate, MissingActuallyFailed, Mismatch or NeverConfirmed."],
  ["truth_final", true, "What the partner really decided: Success, Failed, Pending, Timeout or None."],
  ["truth_known_at", false, "When the partner's answer becomes available. Default: created_at."],
  ["truth_never_confirmed", false, "true if the partner never gives a final answer."],
  ["truth_transient_until", false, "Partner answers FAILED until this time, then the final status."],
];
const PR_COLUMNS: [string, boolean, string][] = [
  ["id", true, "Unique positive whole number per settlement record."],
  ["partner", true, "Gateway name, e.g. NIBSS."],
  ["reference", true, "Reference as the partner wrote it (spaces, quotes or lower case are allowed)."],
  ["amount_kobo", true, "Amount the partner settled, in kobo (net of its fee if it settles net)."],
  ["status", true, "Success, Failed, Pending, Timeout or None."],
  ["settlement_date", false, "yyyy-MM-dd, the business day the record settles for. Default: the linked transaction's date."],
  ["late_delivery", false, "true if it arrives in the T+2 file instead of T+1."],
  ["truth_tx_id", false, "id of the matching transaction, or empty for an orphan."],
];

export default function Datasets() {
  const user = useUser();
  const { data: list, error, reload } = useApi<Dataset[]>("/datasets");
  const { data: profiles } = useApi<Profile[]>("/profiles");
  const [tab, setTab] = useState<"generate" | "upload" | null>(null);
  const [jobs, setJobs] = useState<string[]>([]);
  const [err, setErr] = useState<string | null>(null);
  const [msg, setMsg] = useState<string | null>(null);

  async function remove(d: Dataset) {
    if (!confirm(`Delete dataset "${d.name}" with ${fmtInt(d.txCount)} transactions and all ${d.runCount} runs on it? This cannot be undone.`)) return;
    try { const r = await api<{ jobId: string }>(`/datasets/${d.id}`, { method: "DELETE" }); setJobs((j) => [...j, r.jobId]); reload(); }
    catch (e: any) { setErr(e.message); }
  }
  const started = (jobId: string, note?: string) => { setJobs((j) => [...j, jobId]); setTab(null); setMsg(note ?? null); setErr(null); reload(); };

  const ready = list?.filter((d) => d.status === "ready") ?? [];
  const records = ready.reduce((a, d) => a + d.txCount + d.partnerCount, 0);

  return (
    <>
      <PageHead title="Datasets" sub="Labelled test data stored in MySQL. Generate it from a test profile or upload your own CSV files, then replay it under any engine and runtime settings.">
        {canRun(user) && <>
          <button onClick={() => { setErr(null); setTab("upload"); }}><IconUpload />Upload CSV</button>
          <button className="primary" onClick={() => { setErr(null); setTab("generate"); }}><IconDatabase />New dataset</button>
        </>}
      </PageHead>
      {!tab && <ErrorBox error={error || err} />}
      {msg && <div className="alert ok">{msg}</div>}

      {!list && !error ? <SkeletonStats /> : <div className="grid g4" style={{ marginBottom: 18 }}>
        <Stat label="Datasets" value={fmtInt(list?.length)} hint={`${fmtInt(ready.length)} ready to run`} />
        <Stat label="Records stored" value={fmtInt(records)} hint="Transactions + partner records" />
        <Stat label="Runs on datasets" value={fmtInt(list?.reduce((a, d) => a + d.runCount, 0))} hint="Across all datasets" />
        <Stat label="Test profiles" value={fmtInt(profiles?.length)} hint="Built-in and custom" />
      </div>}

      {jobs.length > 0 && (
        <div className="card white">
          <div className="card-head"><h2>In progress</h2><button className="small ghost" onClick={() => setJobs([])}>Clear</button></div>
          {jobs.map((j) => <JobProgress key={j} jobId={j} onDone={() => reload()} />)}
        </div>
      )}

      {tab && (
        <Modal size="lg" title={tab === "generate" ? "New dataset" : "Upload a dataset"} onClose={() => setTab(null)}
          sub={tab === "generate" ? "Synthetic data with known ground truth, built from a test profile." : "Bring your own ledger and partner settlement file as CSV."}>
          <div className="tabs" role="tablist" aria-label="Create a dataset">
            <button role="tab" aria-selected={tab === "generate"} className={tab === "generate" ? "on" : ""} onClick={() => setTab("generate")}>Generate</button>
            <button role="tab" aria-selected={tab === "upload"} className={tab === "upload" ? "on" : ""} onClick={() => setTab("upload")}>Upload CSV</button>
          </div>
          <ErrorBox error={err} />
          {tab === "generate"
            ? <GeneratePanel profiles={profiles} onStarted={started} onError={setErr} />
            : <UploadPanel profiles={profiles} onStarted={started} onError={setErr} />}
        </Modal>
      )}

      <div className="card tight white">
        <div className="card-head"><h2>All datasets</h2>{list && <span className="muted small">{fmtInt(list.length)} total</span>}</div>
        <div className="table-wrap">
          <table>
            <thead><tr><th>#</th><th>Name</th><th>Business days</th><th>Profile</th><th className="num">Transactions</th><th className="num">Partner records</th><th>Status</th><th className="num">Write time</th><th className="num">Runs</th><th>Created</th><th></th></tr></thead>
            <tbody>
              {!list && !error && <SkeletonRows cols={11} />}
              {list?.length === 0 && <tr><td colSpan={11} className="empty">No datasets yet. Use <b>New dataset</b> or <b>Upload CSV</b> at the top of the page.</td></tr>}
              {list?.map((d) => (
                <tr key={d.id}>
                  <td className="muted">{d.id}</td>
                  <td><Link href={`/datasets/${d.id}`}>{d.name}</Link>{d.error && <div className="small" style={{ color: "var(--critical)" }}>{d.error}</div>}</td>
                  <td className="small" style={{ whiteSpace: "nowrap" }}>{dayRange(d.businessDay, Number(d.days) || 1)}</td>
                  <td>{d.profileName}{d.seed === 0 && <span className="badge info" style={{ marginLeft: 6 }}>uploaded</span>}</td>
                  <td className="num">{fmtInt(d.txCount)}</td><td className="num">{fmtInt(d.partnerCount)}</td>
                  <td><Badge value={d.status} /></td>
                  <td className="num">{fmtMs(d.writeMs)}</td>
                  <td className="num">{d.runCount}</td>
                  <td className="small" style={{ whiteSpace: "nowrap" }}>{fmtDate(d.createdAt)}</td>
                  <td className="right">
                    <div className="row" style={{ justifyContent: "flex-end", flexWrap: "nowrap" }}>
                      {d.status === "ready" && <Link className="btn small" href={`/experiments?datasetId=${d.id}`}>Run</Link>}
                      {canRun(user) && d.status !== "deleting" && <button className="small danger" onClick={() => remove(d)}>Delete</button>}
                    </div>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </div>
    </>
  );
}

type PanelProps = { profiles: Profile[] | null; onStarted: (jobId: string, note?: string) => void; onError: (e: string | null) => void };

function ProfileSelect({ profiles, value, onChange, help }: { profiles: Profile[] | null; value: string; onChange: (v: string) => void; help: React.ReactNode }) {
  return (
    <label className="field"><span>Test profile<HelpTip>{help}</HelpTip></span>
      <select value={value} onChange={(e) => onChange(e.target.value)}>
        {profiles?.map((p) => <option key={p.name} value={p.name}>{p.name}{p.isBuiltin ? "" : " (custom)"}</option>)}
      </select>
    </label>
  );
}

function GeneratePanel({ profiles, onStarted, onError }: PanelProps) {
  const { data: meta } = useApi<any>("/meta");
  const [profile, setProfile] = useState("baseline");
  const [name, setName] = useState("");
  const [volume, setVolume] = useState(100_000);
  const [seed, setSeed] = useState(1);
  const [custom, setCustom] = useState(false);
  const [cond, setCond] = useState<DatasetConditions | null>(null);
  const [runtime, setRuntime] = useState<RuntimeConditions | null>(null);
  const [busy, setBusy] = useState(false);
  const [day, setDay] = useState(today());
  const [days, setDays] = useState(1);

  const selected = profiles?.find((p) => p.name === profile);
  useEffect(() => {
    if (!selected) return;
    setCond(structuredClone(selected.profile.dataset));
    setRuntime(structuredClone(selected.profile.runtime));
    setVolume(selected.profile.dataset.volume);
  }, [selected?.name]); // eslint-disable-line react-hooks/exhaustive-deps

  async function generate() {
    onError(null); setBusy(true);
    try {
      const body: any = { profile, name: name || undefined, volume, seed, businessDay: day, days };
      if (custom && cond) body.conditions = { ...cond, volume, seed, businessDay: day, days };
      if (custom && runtime) body.runtime = runtime;
      const r = await api<{ datasetId: number; jobId: string }>("/datasets", { method: "POST", body });
      onStarted(r.jobId);
    } catch (e: any) { onError(e.message); } finally { setBusy(false); }
  }

  return (
    <div>
      <div className="form-grid">
        <ProfileSelect profiles={profiles} value={profile} onChange={setProfile}
          help="Sets the scenario mix, gateway fees and the runtime conditions runs on this dataset start with. Edit profiles on the Test profiles page." />
        <NumField label="Volume (records)" value={volume} onChange={setVolume} min={100} max={2_000_000} step={1000} hint="100 to 2,000,000"
          help="Number of internal transactions to create. Partner records are created to match them." />
        <NumField label="Data seed" value={seed} onChange={setSeed} hint="Same seed + conditions = same data"
          help="Starting number for the random generator. Change it to get a different dataset with the same mix." />
        <DateFields day={day} days={days} onDay={setDay} onDays={setDays} />
        <label className="field"><span>Name (optional)</span><input value={name} onChange={(e) => setName(e.target.value)} placeholder={`${profile} ${fmtInt(volume)} · ${day}`} /></label>
      </div>
      {selected && <p className="muted small" style={{ marginTop: -4 }}>{selected.description}</p>}
      <div className="row" style={{ marginBottom: 12 }}>
        <span className="muted small">Quick volume:</span>
        {VOLUMES.map((v) => <button key={v} className={`small${v === volume ? " primary" : ""}`} onClick={() => setVolume(v)}>{v >= 1e6 ? `${v / 1e6}M` : `${v / 1000}k`}</button>)}
      </div>
      <label className="small" style={{ display: "block", marginBottom: 12 }}>
        <input type="checkbox" checked={custom} onChange={(e) => setCustom(e.target.checked)} />Customise the profile’s conditions for this dataset
        <HelpTip>Change the scenario mix, partner behaviour, gateway fees and runtime conditions for this dataset only. The profile itself is not changed.</HelpTip>
      </label>
      {custom && cond && runtime && (
        <>
          <DatasetForm value={cond} onChange={setCond} delayProfiles={meta?.delayProfiles} />
          <RuntimeForm value={runtime} onChange={setRuntime} />
        </>
      )}
      <div className="row">
        <button className="primary" onClick={generate} disabled={busy || !Number.isFinite(volume) || !day || !(days >= 1 && days <= 31)}>{busy ? "Starting…" : `Generate ${fmtInt(volume)} records`}</button>
        <span className="muted small">About a minute per million records to write to MySQL.</span>
      </div>
    </div>
  );
}

function UploadPanel({ profiles, onStarted, onError }: PanelProps) {
  const [sampleProfile, setSampleProfile] = useState("baseline");
  const [sampleSize, setSampleSize] = useState(200);
  const [downloading, setDownloading] = useState<string | null>(null);
  const [profile, setProfile] = useState("baseline");
  const [name, setName] = useState("");
  const [txFile, setTxFile] = useState<File | null>(null);
  const [prFile, setPrFile] = useState<File | null>(null);
  const [progress, setProgress] = useState<number | null>(null);
  const [sampleDay, setSampleDay] = useState(today());
  const [sampleDays, setSampleDays] = useState(1);
  const [gateways, setGateways] = useState<GatewayProfile[]>([]);
  const [runtime, setRuntime] = useState<RuntimeConditions | null>(null);
  const chosen = profiles?.find((p) => p.name === profile);
  useEffect(() => {
    if (!chosen) return;
    setGateways(structuredClone(chosen.profile.dataset.gateways ?? []));
    setRuntime(structuredClone(chosen.profile.runtime));
  }, [chosen?.name]); // eslint-disable-line react-hooks/exhaustive-deps

  async function sample(file: "transactions" | "partner") {
    onError(null); setDownloading(file);
    try { await apiDownload(`/datasets/sample?profile=${encodeURIComponent(sampleProfile)}&volume=${sampleSize}&day=${sampleDay}&days=${sampleDays}&file=${file}`, `trrs-sample-${file}.csv`); }
    catch (e: any) { onError(e.message); } finally { setDownloading(null); }
  }

  async function upload() {
    if (!txFile || !prFile) return;
    onError(null); setProgress(0);
    const form = new FormData();
    form.append("transactions", txFile); form.append("partner", prFile); form.append("profile", profile);
    if (name.trim()) form.append("name", name.trim());
    form.append("gateways", JSON.stringify(gateways));
    if (runtime) form.append("runtime", JSON.stringify(runtime));
    try {
      const r = await apiUpload<{ jobId: string; transactions: number; partnerRecords: number; businessDay: string; days: number }>("/datasets/upload", form, setProgress);
      onStarted(r.jobId, `Files accepted: ${fmtInt(r.transactions)} transactions and ${fmtInt(r.partnerRecords)} partner records covering ${dayRange(r.businessDay, r.days)}. Saving to the database now.`);
    } catch (e: any) { onError(e.message); } finally { setProgress(null); }
  }

  return (
    <div className="steps">
      <div className="step">
        <div className="step-n">1</div>
        <div>
          <h2>Download the sample files</h2>
          <div className="desc">A dataset is two CSV files: your <b>transactions</b> (the internal ledger) and the <b>partner</b> settlement file. The samples are real generated data you can open in Excel or Google Sheets to see the exact format.</div>
          <div className="form-grid">
            <ProfileSelect profiles={profiles} value={sampleProfile} onChange={setSampleProfile} help="The sample is generated with this profile's scenario mix and gateway fees." />
            <DateFields day={sampleDay} days={sampleDays} onDay={setSampleDay} onDays={setSampleDays} />
            <label className="field"><span>Rows</span>
              <select value={sampleSize} onChange={(e) => setSampleSize(Number(e.target.value))}>
                {SAMPLE_SIZES.map((s) => <option key={s} value={s}>{fmtInt(s)} transactions</option>)}
              </select>
            </label>
          </div>
          <div className="row">
            <button onClick={() => sample("transactions")} disabled={!!downloading}><IconDownload />{downloading === "transactions" ? "Preparing…" : "transactions.csv"}</button>
            <button onClick={() => sample("partner")} disabled={!!downloading}><IconDownload />{downloading === "partner" ? "Preparing…" : "partner.csv"}</button>
          </div>
        </div>
      </div>

      <div className="step">
        <div className="step-n">2</div>
        <div>
          <h2>Fill in your data</h2>
          <div className="desc">Keep the header row and replace the rows with your own. Columns marked <b>required</b> must have a value. Use your real dates: the data can cover up to 31 days, and each day is reconciled the next morning against the partner records settled for that day.</div>
          <details>
            <summary>Column reference</summary>
            <div className="grid g2">
              <ColumnTable title="transactions.csv" cols={TX_COLUMNS} />
              <ColumnTable title="partner.csv" cols={PR_COLUMNS} />
            </div>
          </details>
        </div>
      </div>

      <div className="step">
        <div className="step-n">3</div>
        <div>
          <h2>Upload both files</h2>
          <div className="desc">The files are checked first. If anything is wrong you will see the line number and the problem, and nothing is saved.</div>
          <div className="grid g2" style={{ gap: 12 }}>
            <FileDrop label="Transactions file" file={txFile} onFile={setTxFile} />
            <FileDrop label="Partner settlement file" file={prFile} onFile={setPrFile} />
          </div>
          <div className="form-grid" style={{ maxWidth: 560 }}>
            <ProfileSelect profiles={profiles} value={profile} onChange={setProfile}
              help="Fills in the gateway fees and default runtime conditions below as a starting point. The scenario mix and dates come from your files." />
            <label className="field"><span>Name (optional)</span><input value={name} onChange={(e) => setName(e.target.value)} placeholder={txFile ? `Upload ${txFile.name.replace(/\.csv$/i, "")}` : "e.g. March ledger"} /></label>
          </div>
          <details style={{ marginBottom: 12 }}>
            <summary>Gateway fees and runtime conditions <span className="muted small" style={{ fontWeight: 400 }}>· starting from {profile}</span></summary>
            <p className="muted small">Set these to match your partners: the fee each gateway deducts, whether it settles net, and how often it settles late. Runtime conditions are only defaults; every run can change them.</p>
            <GatewayTable value={gateways} onChange={setGateways} />
            {runtime && <RuntimeForm value={runtime} onChange={setRuntime} />}
          </details>
          {progress != null && (
            <div style={{ margin: "4px 0 12px", maxWidth: 560 }}>
              <div className="row small" style={{ justifyContent: "space-between", marginBottom: 4 }}><span>{progress < 1 ? "Uploading…" : "Checking the files…"}</span><span className="muted">{Math.round(progress * 100)}%</span></div>
              <div className="progress"><div style={{ width: `${progress * 100}%` }} /></div>
            </div>
          )}
          <button className="primary" onClick={upload} disabled={!txFile || !prFile || progress != null}><IconUpload />Upload dataset</button>
        </div>
      </div>
    </div>
  );
}

function ColumnTable({ title, cols }: { title: string; cols: [string, boolean, string][] }) {
  return (
    <div className="card white tight" style={{ marginBottom: 0 }}>
      <h2>{title}</h2>
      <table>
        <tbody>{cols.map(([c, req, d]) => (
          <tr key={c}><td style={{ whiteSpace: "nowrap" }}><code>{c}</code><div>{req ? <span className="badge warning">required</span> : <span className="muted small">optional</span>}</div></td><td className="small">{d}</td></tr>
        ))}</tbody>
      </table>
    </div>
  );
}

function FileDrop({ label, file, onFile }: { label: string; file: File | null; onFile: (f: File | null) => void }) {
  const [over, setOver] = useState(false);
  return (
    <label className={`drop${over ? " over" : ""}${file ? " has" : ""}`}
      onDragOver={(e) => { e.preventDefault(); setOver(true); }} onDragLeave={() => setOver(false)}
      onDrop={(e) => { e.preventDefault(); setOver(false); const f = e.dataTransfer.files?.[0]; if (f) onFile(f); }}>
      <input type="file" accept=".csv,text/csv" onChange={(e) => onFile(e.target.files?.[0] ?? null)} />
      {file ? (
        <div className="row" style={{ flexWrap: "nowrap" }}>
          <IconFile style={{ width: 22, height: 22, color: "var(--good)", flex: "none" }} />
          <div style={{ minWidth: 0, flex: 1 }}><div className="t" style={{ overflow: "hidden", textOverflow: "ellipsis" }}>{file.name}</div><div className="s">{label} · {(file.size / 1024 / 1024).toFixed(file.size > 1e6 ? 1 : 2)} MB</div></div>
          <button className="small ghost" onClick={(e) => { e.preventDefault(); onFile(null); }}>Remove</button>
        </div>
      ) : (
        <><div className="t">{label}</div><div className="s">Drop a .csv here or click to choose</div></>
      )}
    </label>
  );
}
