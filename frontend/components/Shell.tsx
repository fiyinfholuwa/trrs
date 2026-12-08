"use client";
import Link from "next/link";
import { usePathname, useRouter } from "next/navigation";
import { createContext, useContext, useEffect, useState } from "react";
import { clearSession, getToken, getUser, User } from "@/lib/api";
import { Guide, guideFor } from "@/lib/help";
import { PageSkeleton, Skeleton } from "./ui";
import {
  IconClose, IconCompare, IconDashboard, IconDatabase, IconInbox, IconList, IconLogout, IconPlay, IconRules, IconSidebar, IconSliders, IconUsers,
} from "./icons";

const UserContext = createContext<User | null>(null);
export const useUser = () => useContext(UserContext);

type NavItem = { href: string; label: string; icon: React.ComponentType<React.SVGProps<SVGSVGElement>>; section?: string; admin?: boolean };
const NAV: NavItem[] = [
  { href: "/", label: "Dashboard", icon: IconDashboard, section: "Operations" },
  { href: "/exceptions", label: "Exception queue", icon: IconInbox },
  { href: "/transactions", label: "Transactions", icon: IconList },
  { href: "/datasets", label: "Datasets", icon: IconDatabase, section: "Testing" },
  { href: "/profiles", label: "Test profiles", icon: IconSliders },
  { href: "/experiments", label: "Runs & sweeps", icon: IconPlay },
  { href: "/compare", label: "Compare runs", icon: IconCompare },
  { href: "/rules", label: "Rules & settings", icon: IconRules, section: "Configuration" },
  { href: "/users", label: "Users", icon: IconUsers, admin: true },
];

const SEEN_KEY = "trrs.guides-seen";
const initials = (n: string) => n.split(/\s+/).filter(Boolean).slice(0, 2).map((w) => w[0]!.toUpperCase()).join("") || "?";

export default function Shell({ children }: { children: React.ReactNode }) {
  const path = usePathname();
  const router = useRouter();
  const [user, setUser] = useState<User | null>(null);
  const [ready, setReady] = useState(false);
  const [navOpen, setNavOpen] = useState(true);
  const [guideOpen, setGuideOpen] = useState(false);
  const [unseen, setUnseen] = useState(false);
  const guide = guideFor(path);

  useEffect(() => {
    if (path === "/login") { setReady(true); return; }
    const u = getUser();
    if (!getToken() || !u) { router.replace("/login"); return; }
    setUser(u); setReady(true);
  }, [path, router]);

  // A dot on the ? button marks pages whose guide has not been opened yet.
  useEffect(() => {
    try { setUnseen(!(JSON.parse(localStorage.getItem(SEEN_KEY) ?? "[]") as string[]).includes(guide?.title ?? "")); } catch { setUnseen(false); }
  }, [guide?.title]);
  useEffect(() => {
    if (!guideOpen || !guide) return;
    try {
      const seen = new Set<string>(JSON.parse(localStorage.getItem(SEEN_KEY) ?? "[]"));
      seen.add(guide.title); localStorage.setItem(SEEN_KEY, JSON.stringify([...seen])); setUnseen(false);
    } catch { /* storage unavailable */ }
  }, [guideOpen, guide]);

  // "?" toggles the guide, Esc closes it (ignored while typing in a field).
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      const el = e.target as HTMLElement;
      if (el.closest("input, textarea, select, [contenteditable]")) return;
      if (e.key === "?") { e.preventDefault(); setGuideOpen((o) => !o); }
      if (e.key === "Escape") setGuideOpen(false);
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, []);

  if (path === "/login") return <>{children}</>;
  if (!ready || !user) return (
    <div className="shell-sk" aria-busy="true">
      <nav className="nav"><Skeleton w={140} h={28} r={9} style={{ margin: "2px 8px 22px" }} />
        {Array.from({ length: 9 }, (_, i) => <Skeleton key={i} w={i % 3 === 0 ? 70 : 150} h={i % 3 === 0 ? 9 : 14} />)}</nav>
      <div className="content"><header className="topbar"><Skeleton w={180} h={14} /></header><main className="main"><PageSkeleton stats /></main></div>
    </div>
  );

  const active = (href: string) => (href === "/" ? path === "/" : path.startsWith(href));
  return (
    <UserContext.Provider value={user}>
      <div className={`shell${guideOpen ? " with-guide" : ""}${navOpen ? "" : " no-nav"}`}>
        {navOpen && (
          <nav className="nav" aria-label="Main">
            <div className="brand-row">
              <div className="brand-mark">TR</div>
              <div><div className="brand">TRRS</div><div className="brand-sub">Transaction Recovery &amp; Reconciliation</div></div>
            </div>
            {NAV.filter((n) => !n.admin || user.role === "admin").map((n) => (
              <div key={n.href}>
                {n.section && <div className="section">{n.section}</div>}
                <Link href={n.href} className={active(n.href) ? "active" : ""} aria-current={active(n.href) ? "page" : undefined}>
                  <n.icon />{n.label}
                </Link>
              </div>
            ))}
            <div className="who">
              <div className="avatar" aria-hidden>{initials(user.fullName)}</div>
              <div style={{ minWidth: 0, flex: 1 }}>
                <div className="name">{user.fullName}</div>
                <div className="role">{user.username} · {user.role}</div>
              </div>
              <button className="icon-btn" title="Sign out" aria-label="Sign out" onClick={() => { clearSession(); router.replace("/login"); }}><IconLogout /></button>
            </div>
          </nav>
        )}
        <div className="content">
          <header className="topbar">
            <button className="icon-btn" aria-label={navOpen ? "Hide menu" : "Show menu"} title={navOpen ? "Hide menu" : "Show menu"} onClick={() => setNavOpen((o) => !o)}><IconSidebar /></button>
            <div className="crumbs">
              <span>{guide?.section ?? "TRRS"}</span><span className="sep">/</span><b>{guide?.title ?? "Page"}</b>
            </div>
            <div className="spacer" />
            {guide && (
              <button className={`help-btn${guideOpen ? " on" : ""}`} onClick={() => setGuideOpen((o) => !o)} aria-expanded={guideOpen}
                title="What is this page? (press ?)">
                <span className="q">?</span>{guideOpen ? "Hide guide" : "Page guide"}
                {unseen && !guideOpen && <span className="ping" style={{ position: "static", width: 7, height: 7, borderRadius: "50%", background: "var(--accent)" }} aria-label="not read yet" />}
              </button>
            )}
          </header>
          <main className="main">{children}</main>
        </div>
        {guideOpen && guide && <GuidePanel guide={guide} onClose={() => setGuideOpen(false)} />}
      </div>
    </UserContext.Provider>
  );
}

const H = ({ html }: { html: string }) => <span dangerouslySetInnerHTML={{ __html: html }} />; // static text from lib/help.ts only

function GuidePanel({ guide, onClose }: { guide: Guide; onClose: () => void }) {
  return (
    <aside className="guide" aria-label="Page guide">
      <div className="guide-head"><h2>{guide.title}</h2><button className="icon-btn" aria-label="Close guide" onClick={onClose}><IconClose /></button></div>
      <div className="kicker">Page guide · {guide.section}</div>
      <div className="lead">{guide.lead}</div>
      {guide.see && <section><h3>On this page</h3><ul>{guide.see.map((s, i) => <li key={i}><H html={s} /></li>)}</ul></section>}
      {guide.steps && <section><h3>How to use it</h3><ol>{guide.steps.map((s, i) => <li key={i}><H html={s} /></li>)}</ol></section>}
      {guide.terms && <section><h3>Terms</h3><dl>{guide.terms.map(([t, d]) => <div key={t}><dt>{t}</dt><dd>{d}</dd></div>)}</dl></section>}
      {guide.tip && <section><div className="alert note" style={{ margin: 0 }}>{guide.tip}</div></section>}
      <div className="foot">Press <kbd>?</kbd> to open or close this guide, <kbd>Esc</kbd> to close.</div>
    </aside>
  );
}
