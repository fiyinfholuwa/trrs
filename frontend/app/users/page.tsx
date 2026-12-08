"use client";
import { useState } from "react";
import { api } from "@/lib/api";
import { fmtDate } from "@/lib/format";
import { Badge, ErrorBox, Modal, PageHead, useApi, SkeletonRows } from "@/components/ui";

export default function Users() {
  const { data: users, reload, error } = useApi<any[]>("/users");
  const [u, setU] = useState({ username: "", fullName: "", role: "analyst", password: "" });
  const [err, setErr] = useState<string | null>(null);
  const [pw, setPw] = useState({ currentPassword: "", newPassword: "" });
  const [ok, setOk] = useState<string | null>(null);
  const [dialog, setDialog] = useState<"add" | "password" | null>(null);

  async function create() {
    try { await api("/users", { method: "POST", body: u }); setOk(`User ${u.username} was added.`); setU({ username: "", fullName: "", role: "analyst", password: "" }); reload(); setErr(null); setDialog(null); }
    catch (e: any) { setErr(e.message); }
  }
  async function update(id: number, body: any) { try { await api(`/users/${id}`, { method: "PUT", body }); reload(); } catch (e: any) { setErr(e.message); } }
  async function changePw() {
    try { await api("/auth/change-password", { method: "POST", body: pw }); setOk("Your password was changed."); setPw({ currentPassword: "", newPassword: "" }); setErr(null); setDialog(null); }
    catch (e: any) { setErr(e.message); }
  }

  return (
    <>
      <PageHead title="Users" sub="Admins change rules and settings; analysts run tests and resolve exceptions; viewers read.">
        <button onClick={() => { setErr(null); setOk(null); setDialog("password"); }}>Change my password</button>
        <button className="primary" onClick={() => { setErr(null); setOk(null); setDialog("add"); }}>Add user</button>
      </PageHead>
      {!dialog && <ErrorBox error={error || err} />}
      {ok && <div className="alert ok">{ok}</div>}
      {dialog === "add" && (
        <Modal title="Add user" sub="The person signs in with this username and password." onClose={() => setDialog(null)}
          footer={<><button onClick={() => setDialog(null)}>Cancel</button><button className="primary" onClick={create}>Add user</button></>}>
          <ErrorBox error={err} />
          <div className="form-grid">
            <label className="field"><span>Username</span><input autoFocus value={u.username} onChange={(e) => setU({ ...u, username: e.target.value })} /></label>
            <label className="field"><span>Full name</span><input value={u.fullName} onChange={(e) => setU({ ...u, fullName: e.target.value })} /></label>
            <label className="field"><span>Role</span><select value={u.role} onChange={(e) => setU({ ...u, role: e.target.value })}><option>admin</option><option>analyst</option><option>viewer</option></select>
              <small>{u.role === "admin" ? "Everything, including rules, settings and users" : u.role === "analyst" ? "Datasets, runs and resolving exceptions" : "Read-only"}</small></label>
            <label className="field"><span>Password</span><input type="password" autoComplete="new-password" value={u.password} onChange={(e) => setU({ ...u, password: e.target.value })} /><small>At least 8 characters</small></label>
          </div>
        </Modal>
      )}
      {dialog === "password" && (
        <Modal title="Change my password" onClose={() => setDialog(null)}
          footer={<><button onClick={() => setDialog(null)}>Cancel</button><button className="primary" onClick={changePw}>Change password</button></>}>
          <ErrorBox error={err} />
          <label className="field"><span>Current password</span><input autoFocus type="password" autoComplete="current-password" value={pw.currentPassword} onChange={(e) => setPw({ ...pw, currentPassword: e.target.value })} /></label>
          <label className="field"><span>New password</span><input type="password" autoComplete="new-password" value={pw.newPassword} onChange={(e) => setPw({ ...pw, newPassword: e.target.value })} /><small>At least 8 characters</small></label>
        </Modal>
      )}
      <div className="card tight white">
        <table>
          <thead><tr><th>Username</th><th>Name</th><th>Role</th><th>Status</th><th>Created</th><th></th></tr></thead>
          <tbody>{!users && !error && <SkeletonRows rows={4} cols={6} />}{users?.map((x) => (
            <tr key={x.id}><td>{x.username}</td><td>{x.fullName}</td>
              <td><select value={x.role} onChange={(e) => update(x.id, { role: e.target.value })} style={{ width: 110 }}><option>admin</option><option>analyst</option><option>viewer</option></select></td>
              <td><Badge value={x.isActive ? "active" : "disabled"} kind={x.isActive ? "good" : ""} /></td><td className="small">{fmtDate(x.createdAt)}</td>
              <td><button className="small" onClick={() => update(x.id, { isActive: !x.isActive })}>{x.isActive ? "Disable" : "Enable"}</button></td></tr>
          ))}</tbody>
        </table>
      </div>
    </>
  );
}
