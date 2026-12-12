import { useState } from "react";
import { Check, Copy, Plus, UserPlus } from "lucide-react";
import { Link, useNavigate, useParams } from "react-router-dom";
import { useWorkspace } from "./workspace";
import { api } from "./util/api";
import { useResource } from "./util/useResource";
import { PendingTransfers } from "./TransferDialog";

const roles = { viewer: "Læser", operator: "Driftsmedarbejder", admin: "Administrator", owner: "Ejer" };

function RoleFields({ value, set, owner, transfer }) {
  return <>
    <label className="ud-field">Rolle
      <select value={value.role} onChange={e => set({ ...value, role: e.target.value })}>
        <option value="viewer">{roles.viewer}</option>
        <option value="operator">{roles.operator}</option>
        {owner && <option value="admin">{roles.admin}</option>}
        {owner && transfer && <option value="owner">Overdrag ejerskab</option>}
      </select>
    </label>
    {value.role === "operator" && <label className="ud-check">
      <input type="checkbox" checked={!!value.canPublish} onChange={e => set({ ...value, canPublish: e.target.checked })}/>
      Må udgive status
    </label>}
  </>;
}

function Member({ member, refresh }) {
  const { workspace, user, canManage, reload } = useWorkspace();
  const [edit, setEdit] = useState(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const owner = workspace.role === "owner";
  const mine = member.id === user.id;
  const allowed = canManage && !mine && member.role !== "owner" && (owner || member.role !== "admin");
  async function save(remove) {
    if (remove && !window.confirm("Fjern " + member.name + " fra " + workspace.name + "?")) return;
    if (!remove && edit.role === "owner" && !window.confirm("Giv " + member.name + " ejerskabet? Du bliver administrator.")) return;
    setBusy(true);
    setError("");
    try {
      await api("/workspaces/members/" + member.id, remove ? "DELETE" : "PUT", remove ? null : edit);
      setEdit(null);
      await Promise.all([refresh(), reload()]);
    } catch (e) { setError(e.message); }
    finally { setBusy(false); }
  }
  return <div className="ud-row">
    <div><strong>{member.name}{mine && " (dig)"}</strong><br/><small>{member.email}</small></div>
    {allowed && edit ? <div className="ud-actions">
      <RoleFields value={edit} set={setEdit} owner={owner} transfer/>
      <button disabled={busy} className="ud-primary" onClick={() => save(false)}>Gem</button>
      <button disabled={busy} onClick={() => setEdit(null)}>Annullér</button>
      <button disabled={busy} className="ud-danger" onClick={() => save(true)}>Fjern</button>
    </div> : <div className="ud-actions">
      <small>{roles[member.role]}{member.role === "operator" && member.canPublish && " med udgivelsesret"}</small>
      {allowed && <button aria-label={"Redigér " + member.name} onClick={() => setEdit({ role:member.role, canPublish:member.canPublish })}>Redigér</button>}
    </div>}
    {error && <span className="ud-error" role="alert">{error}</span>}
  </div>;
}

function Invite() {
  const { workspace } = useWorkspace();
  const [grant, setGrant] = useState({ role:"viewer", canPublish:false });
  const [busy, setBusy] = useState(false);
  const [url, setUrl] = useState("");
  const [error, setError] = useState("");
  const [copied, setCopied] = useState(false);

  async function invite(e) {
    e.preventDefault();
    setBusy(true);
    setCopied(false);
    setUrl("");
    setError("");
    try {
      const result = await api("/workspaces/invitations", "POST", grant);
      setUrl(location.origin + "/join/" + encodeURIComponent(result.token));
    } catch (e) { setError(e.message); }
    finally { setBusy(false); }
  }
  async function copy() {
    try { await navigator.clipboard.writeText(url); setCopied(true); }
    catch { setError("Markér og kopiér linket manuelt."); }
  }

  return <section className="ud-stack">
    <h3>Invitér til {workspace.name}</h3>
    <p className="ud-meta">Del linket direkte med én person. Det virker én gang og udløber efter tre dage.</p>
    <form className="ud-fields" onSubmit={invite}>
      <RoleFields value={grant} set={value => { setGrant(value); setUrl(""); }} owner={workspace.role === "owner"}/>
      <button disabled={busy}><UserPlus/>Opret invitation</button>
    </form>
    {url && <div className="ud-fields">
      <label className="ud-field">Invitationslink<input value={url} readOnly onFocus={e => e.currentTarget.select()}/></label>
      <button onClick={copy}>{copied ? <><Check/>Kopieret</> : <><Copy/>Kopiér link</>}</button>
    </div>}
    {error && <p className="ud-error" role="alert">{error}</p>}
  </section>;
}

function Members() {
  const { canManage } = useWorkspace();
  const { data, error, loading, refresh } = useResource("/workspaces/members", true);
  return <section className="ud-panel ud-stack">
    <div>
      <h2>Medlemmer</h2>
      {loading && <p>Henter medlemmer…</p>}
      {error && <p className="ud-error" role="alert">{error}</p>}
      {data?.map(member => <Member key={member.id} member={member} refresh={refresh}/>)}
    </div>
    {canManage && <Invite/>}
  </section>;
}

export default function Team() {
  const { user, workspace, canManage, reload } = useWorkspace();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const { token } = useParams();
  const navigate = useNavigate();

  async function change(path, body, method = "POST") {
    setBusy(true);
    setError("");
    try {
      await api("/workspaces" + path, method, body);
      await reload({ restoreSelection: true });
      navigate("/workspace", { replace: !!token });
    } catch (e) { setError(e.message); }
    finally { setBusy(false); }
  }
  function close() {
    if (window.confirm("Luk arbejdsområdet " + workspace.name + "? Alle medlemmer mister adgangen.")) {
      change("/" + workspace.id, null, "DELETE");
    }
  }

  if (token) return <section className="ud-panel ud-stack">
    <div className="ud-mascot-note"><Daddy variant="coffee"/><h1>Invitation til et arbejdsområde</h1></div>
    <p>Du er logget ind som {user.name} ({user.email}). Ved accept bliver din konto medlem af teamet.</p>
    {error && <p role="alert" className="ud-error">{error}</p>}
    <div className="ud-actions">
      <button className="ud-primary" disabled={busy} onClick={() => change("/join", { token })}>Acceptér invitation</button>
      <Link to="/" className="ud-button">Annullér</Link>
    </div>
  </section>;

  return <>
    <div className="ud-titleline"><h1>{workspace.name}</h1><small>Din rolle er {roles[workspace.role]?.toLowerCase()}</small></div>
    <div className="ud-stack">
      {workspace.personal ? <div className="ud-mascot-note ud-note"><Daddy variant="coffee"/>
        <p>Dette er dit personlige arbejdsområde. Opret et fælles område for at invitere andre.</p>
      </div> : <Members/>}
      {canManage && <PendingTransfers/>}
      <section className="ud-panel ud-stack">
        <h2>Nyt arbejdsområde</h2>
        <form className="ud-fields" onSubmit={e => {
          e.preventDefault();
          change("", { name: new FormData(e.currentTarget).get("name").trim() });
        }}>
          <label className="ud-field">Navn<input name="name" required maxLength={80} pattern=".*\S.*" placeholder="Fx driftsteamet"/></label>
          <button className="ud-primary" disabled={busy}><Plus/>Opret arbejdsområde</button>
        </form>
      </section>
      {workspace.role === "owner" && !workspace.personal &&
        <div><button className="ud-danger" disabled={busy} onClick={close}>Luk arbejdsområdet</button></div>}
      {error && <p role="alert" className="ud-error">{error}</p>}
    </div>
  </>;
}
import Daddy from "./Daddy";
