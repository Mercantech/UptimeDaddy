import Daddy from "./Daddy";
import { createElement, Suspense, useEffect, useRef, useState } from "react";
import { NavLink, Outlet, useLocation, useNavigate } from "react-router-dom";
import {
  Activity, Building2, CalendarDays, CircleAlert, Clock, CodeXml, Globe, Inbox,
  LayoutDashboard, LogOut, Menu, PanelLeft, Settings, Users, Wrench, X,
} from "lucide-react";
import { Workspace, useWorkspace, useWorkspaceProfile } from "./workspace";
import { useOperations } from "./operations/shared";
import { logout } from "./util/auth";
import { refreshExistingPushWorker } from "./util/pushWorker";

const primary = [
  ["/", "Overblik", LayoutDashboard], ["/monitors", "Monitorer", Activity],
  ["/incidents", "Hændelser", CircleAlert], ["/on-call", "Vagtplan", CalendarDays],
];
const secondary = [
  ["/maintenance", "Vedligehold", Wrench], ["/dashboard-builder", "Statussider", Globe],
  ["/workspace", "Arbejdsområde", Users], ["/settings", "Indstillinger", Settings],
  ["/developers", "Holdet bag", CodeXml],
];

function Shell() {
  const { user, workspaces, workspace, canManage, selectWorkspace, error, reload, notice, dismiss } = useWorkspace();
  const operations = useOperations();
  const [folded, setFolded] = useState(() => localStorage.getItem("uptime.folded") === "1");
  const [menu, setMenu] = useState(false);
  const [switchError, setSwitchError] = useState("");
  const [switching, setSwitching] = useState(false);
  const navigate = useNavigate();
  const location = useLocation();
  const toggle = useRef(null);
  const dialog = useRef(null);
  const inboxCount = operations.inboxCount;
  const name = user.name || user.email || "Min konto";

  useEffect(() => {
    const item = [...primary, ...secondary, ["/inbox", "Indbakke"]].find(([url]) =>
      location.pathname === url || location.pathname.startsWith(url + "/"));
    document.title = (item?.[1] || "Arbejdsområde") + " – " + workspace.name + " – UptimeDaddy";
  }, [location.pathname, workspace.name]);

  async function changeWorkspace(id) {
    setSwitching(true);
    setSwitchError("");
    try {
      await selectWorkspace(workspaces.find(w => String(w.id) === id).id);
      navigate("/");
    } catch (e) {
      setSwitchError(e.message);
      await reload();
    } finally { setSwitching(false); }
  }
  function fold() {
    localStorage.setItem("uptime.folded", folded ? "0" : "1");
    setFolded(!folded);
  }
  const link = ([path, label, icon]) => (path !== "/dashboard-builder" || canManage) &&
    <NavLink key={path} end={path === "/"} to={path} title={label} aria-label={label}
      className="ud-nav-link" onClick={() => dialog.current?.close()}>{createElement(icon)}<span>{label}</span></NavLink>;

  return <div className="ud-shell" data-folded={folded}>
    <a className="ud-skip" href="#indhold">Gå til indhold</a>
    <aside className="ud-rail">
      <header className="ud-tools">
        <div className="ud-logo">
          <NavLink className="ud-brand" to="/" aria-label="UptimeDaddy" title="UptimeDaddy">
            <Daddy variant="peek"/><span>UptimeDaddy</span>
          </NavLink>
          <button type="button" className="ud-plain ud-fold" onClick={fold} aria-expanded={!folded}
            aria-label={folded ? "Fold menuen ud" : "Klap menuen sammen"} title={folded ? "Fold menuen ud" : "Klap menuen sammen"}><PanelLeft/></button>
        </div>
        <div className="ud-picker"><Building2/>
          <select aria-label="Arbejdsområde" title={"Skift arbejdsområde, nu " + workspace.name}
            disabled={switching} value={workspace.id} onChange={e => changeWorkspace(e.target.value)}>
            {workspaces.map(w => <option key={w.id} value={w.id}>{w.name}</option>)}
          </select>
        </div>
        <NavLink className="ud-nav-link ud-inbox" to="/inbox" title="Min indbakke"
          aria-label={"Indbakke" + (inboxCount > 0 ? ", " + inboxCount + " afventer handling" : "")}>
          <Inbox/><span>Indbakke</span>{inboxCount > 0 && <b>{inboxCount}</b>}
        </NavLink>
        <button className="ud-menu" ref={toggle} aria-label="Flere sider" aria-expanded={menu}
          onClick={() => { setMenu(true); dialog.current.showModal(); }}><Menu/></button>
      </header>
      <nav className="ud-primary-nav" aria-label="I arbejdsområdet">{primary.map(link)}</nav>
      <nav className="ud-extra-nav" aria-label="Administration">{secondary.map(link)}</nav>
      <div className="ud-profile">
        {operations.onCall && <NavLink to="/on-call" className="ud-nav-link" title={"På vagt – " + operations.onCall}><Clock/><span>På vagt: {operations.onCall}</span></NavLink>}
        <button className="ud-nav-link ud-plain" onClick={() => logout()} title={"Log ud som " + name} aria-label="Log ud">
          <LogOut/><span>Log ud</span>
        </button>
      </div>
    </aside>
    <dialog className="ud-more" ref={dialog} onClose={() => { setMenu(false); toggle.current?.focus(); }} aria-label="Flere sider">
      <div className="ud-between"><div className="ud-actions"><Daddy variant="coffee"/><strong>{name}</strong></div><button aria-label="Luk menu" onClick={() => dialog.current.close()}><X/></button></div>
      <nav aria-label="Andre sider">{secondary.map(link)}</nav>
      <button className="ud-nav-link ud-plain" onClick={() => logout()}><LogOut/>Log ud</button>
    </dialog>
    <main className="ud-body" id="indhold" tabIndex={-1}>
      {notice && <div role="status" className="ud-note">{notice} <button onClick={dismiss}>Luk</button></div>}
      {(error || switchError) && <div role="alert" className="ud-error">{switchError || error} <button onClick={() => { setSwitchError(""); reload(); }}>Opdatér</button></div>}
      <Suspense fallback={<p role="status">Indlæser…</p>}>
        <Outlet context={operations}/>
      </Suspense>
    </main>
  </div>;
}

export default function PrivateLayout() {
  const profile = useWorkspaceProfile();
  useEffect(() => {
    // Offline browsers keep the current worker and retry on the next visit.
    refreshExistingPushWorker().catch(() => {});
  }, []);
  if (!profile.workspace) return <main className="ud-entry">
    <section className="ud-welcome"><Daddy variant="coffee"/>
    {profile.error ? <><h1>Kunne ikke åbne dit område</h1>
      <p role="alert">{profile.error}</p><button className="ud-primary" onClick={profile.reload}>Prøv igen</button>
      <button onClick={() => logout()}>Log ud</button>
    </> : <p role="status">Henter arbejdsområder…</p>}
    </section>
  </main>;
  return <Workspace.Provider value={profile}><Shell key={profile.workspace.id}/></Workspace.Provider>;
}
