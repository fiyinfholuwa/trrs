"use client";
import { useRouter } from "next/navigation";
import { useState } from "react";
import { api, setSession, User } from "@/lib/api";

export default function Login() {
  const router = useRouter();
  const [username, setUsername] = useState("");
  const [password, setPassword] = useState("");
  const [show, setShow] = useState(false);
  const [help, setHelp] = useState(false);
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
    <main className="login">
      <form className="login-box" onSubmit={submit} noValidate>
        <div className="brand-mark login-mark">TR</div>
        <h1>Sign in to TRRS</h1>
        <p className="login-sub">Transaction Recovery &amp; Reconciliation</p>

        {error && <div className="login-error" role="alert">{error}</div>}

        <label className="field"><span>Username</span>
          <input autoFocus value={username} onChange={(e) => setUsername(e.target.value)} autoComplete="username" />
        </label>
        <label className="field"><span>Password</span>
          <div className="pw">
            <input type={show ? "text" : "password"} value={password} onChange={(e) => setPassword(e.target.value)} autoComplete="current-password" />
            <button type="button" onClick={() => setShow((s) => !s)} aria-label={show ? "Hide password" : "Show password"}>{show ? "Hide" : "Show"}</button>
          </div>
        </label>

        <button className="primary login-btn" disabled={busy || !username.trim() || !password}>{busy ? "Signing in…" : "Sign in"}</button>

        <p className="login-help">
          {help
            ? <>Accounts are created by an administrator. Ask them to add you or reset your password.</>
            : <button type="button" className="link" onClick={() => setHelp(true)}>Trouble signing in?</button>}
        </p>
      </form>
    </main>
  );
}
