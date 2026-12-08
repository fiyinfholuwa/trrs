"use client";
import { useRouter } from "next/navigation";
import { useState } from "react";
import { api, setSession, User } from "@/lib/api";
import { ErrorBox } from "@/components/ui";
import { IconRefresh, IconScale, IconShield } from "@/components/icons";

const POINTS = [
  { icon: IconRefresh, title: "Recover stuck payments", text: "Rules re-query pending transactions, confirm successes and reverse confirmed failures automatically." },
  { icon: IconScale, title: "Reconcile with partners", text: "Match the internal ledger against gateway settlement files and flag mismatches and orphans." },
  { icon: IconShield, title: "Measure before you trust", text: "Replay labelled datasets under different settings and score every decision against the ground truth." },
];

export default function Login() {
  const router = useRouter();
  const [username, setUsername] = useState("");
  const [password, setPassword] = useState("");
  const [show, setShow] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function submit(e: React.FormEvent) {
    e.preventDefault(); setBusy(true); setError(null);
    try {
      const r = await api<{ token: string; user: User }>("/auth/login", { method: "POST", body: { username: username.trim(), password } });
      setSession(r.token, r.user);
      router.replace("/");
    } catch (err: any) { setError(err.message); } finally { setBusy(false); }
  }

  return (
    <div className="auth">
      <aside className="auth-side">
        <div className="brand-row" style={{ padding: 0 }}>
          <div className="brand-mark">TR</div>
          <div><div className="brand" style={{ color: "#fff" }}>TRRS</div><div className="brand-sub">Transaction Recovery &amp; Reconciliation System</div></div>
        </div>
        <div>
          <h1>Fewer stuck payments, fewer manual cases.</h1>
          <p className="lede">A rule-based engine for digital payment platforms, with a test bench to prove how well it works on your data.</p>
        </div>
        <div className="auth-points">
          {POINTS.map((p) => (
            <div className="auth-point" key={p.title}>
              <div className="ic"><p.icon /></div>
              <div><b>{p.title}</b><span>{p.text}</span></div>
            </div>
          ))}
        </div>
        <div className="auth-foot">Access is by invitation. Sessions end after a period of inactivity.</div>
      </aside>

      <main className="auth-main">
        <form className="auth-card" onSubmit={submit} noValidate>
          <h2>Sign in</h2>
          <p className="sub">Use the account an administrator created for you.</p>
          <ErrorBox error={error} />
          <label className="field"><span>Username</span>
            <input autoFocus value={username} onChange={(e) => setUsername(e.target.value)} autoComplete="username" placeholder="e.g. jdoe" />
          </label>
          <label className="field"><span>Password</span>
            <div className="pw">
              <input type={show ? "text" : "password"} value={password} onChange={(e) => setPassword(e.target.value)} autoComplete="current-password" placeholder="Your password" />
              <button type="button" onClick={() => setShow((s) => !s)} aria-label={show ? "Hide password" : "Show password"}>{show ? "Hide" : "Show"}</button>
            </div>
          </label>
          <button className="primary" disabled={busy || !username.trim() || !password}>{busy ? "Signing in…" : "Sign in"}</button>

          <details className="auth-help">
            <summary>Need help signing in?</summary>
            <p>There is no self sign-up. Ask a TRRS administrator to create your account or reset your password on the <b>Users</b> page.</p>
            <p style={{ marginBottom: 0 }}>What you can do depends on your role:</p>
            <div className="roles">
              <div><b>Admin</b>: everything, including rules, settings and user accounts.</div>
              <div><b>Analyst</b>: generate or upload datasets, run tests and resolve exceptions.</div>
              <div><b>Viewer</b>: read-only access to dashboards and results.</div>
            </div>
          </details>
        </form>
      </main>
    </div>
  );
}
