import { useEffect, useRef, useState } from "react";
import { Link } from "react-router-dom";
import { ArrowDown, ArrowUp, Check, CodeXml, Copy, ExternalLink, Eye, Monitor, Plus, Share2, Smartphone, Trash2, X } from "lucide-react";
import { useWorkspace } from "../../workspace";
import { api } from "../../util/api";
import { useResource } from "../../util/useResource";
import { PublicStatus } from "../publicBoard/PublicBoardPage";
import "./dashboardBuilder.css";

const endpoint = "/dashboard-boards";
const profileDefaults = { color:"#0a694d", title:"", logo:null, domain:"", groups:{} };
const stateOf = stats => stats?.maintenanceNow ? "maintenance" :
  stats?.isUp == null ? "unknown" : stats.isUp ? "up" : "down";

function Preview({ draft, monitors, close }) {
  const ref = useRef(null);
  const [mobile, setMobile] = useState(false);
  useEffect(() => {
    const node = ref.current;
    node.showModal();
    return () => node.close();
  }, []);
  const items = draft.items.map((row, i) => {
    const rollup = monitors.find(m => m.id === row.monitorId)?.rollup || {};
    return { monitorId:row.monitorId, displayLabel:row.displayLabel?.trim() || "Tjeneste " + (i + 1), group:draft.profile.groups[row.monitorId],
      rollup, status:stateOf(rollup) };
  });
  const status = ["down","maintenance","unknown","up"].find(s => items.some(i => i.status === s)) || "empty";
  return <dialog className="builder-preview" ref={ref} aria-label="Forhåndsvisning" onCancel={close}>
    <div className="ud-between">
      <h2>Forhåndsvisning</h2>
      <div className="ud-actions">
        <button aria-pressed={!mobile} onClick={() => setMobile(false)}><Monitor/>Computer</button>
        <button aria-pressed={mobile} onClick={() => setMobile(true)}><Smartphone/>Mobil</button>
        <button aria-label="Luk" onClick={close}><X/></button>
      </div>
    </div>
    <div className="builder-frame" data-mobile={mobile}>
      <PublicStatus data={{ name:draft.name, ...draft.profile, items, status }} hours={24}/>
    </div>
  </dialog>;
}

function Share({ board }) {
  const [note, setNote] = useState("");
  const url = location.origin + "/b/" + encodeURIComponent(board.name.toUpperCase());
  const custom = board.profile?.verifiedAt && board.profile.domain;
  const embed = '<iframe src="' + url + '" title="Driftsstatus" width="100%" height="480" loading="lazy" style="border:0"></iframe>';
  async function copy(value) {
    try { await navigator.clipboard.writeText(value); setNote("Kopieret."); }
    catch { setNote("Markér og kopiér feltet manuelt."); }
  }
  async function share() {
    try { await navigator.share({ title:board.profile?.title || board.name, url }); }
    catch (e) { if (e.name !== "AbortError") setNote(e.message); }
  }
  return <section className="ud-panel ud-stack">
    <h2>Del den udgivne side</h2>
    <a target="_blank" rel="noopener noreferrer" href={url}>{url} <ExternalLink size={16}/></a>
    {custom && <a target="_blank" rel="noopener noreferrer" href={"https://" + custom}>https://{custom}</a>}
    <div className="ud-actions">
      <button onClick={() => copy(url)}><Copy/>Kopiér link</button>
      {navigator.share && <button onClick={share}><Share2/>Del link</button>}
      <button onClick={() => copy(embed)}><CodeXml/>Kopiér iframe</button>
      {note && <span role="status">{note}</span>}
    </div>
    <details className="builder-embed"><summary>Indlejring og kode</summary>
      <textarea rows={4} readOnly aria-label="Indlejringskode" onFocus={e => e.currentTarget.select()} value={embed}/>
      <iframe width="100%" height="420" loading="lazy" title="Udgivet statusside" src={url}/>
    </details>
  </section>;
}

function Editor({ board, monitors, refresh, remove }) {
  const [draft, setDraft] = useState(null);
  const [preview, show] = useState(false);
  const [feedback, set] = useState({});
  const original = {
    ...board, profile: { ...profileDefaults, ...board.profile, groups:board.profile?.groups || {} },
    items:[...board.items].sort((a,b) => a.sortOrder - b.sortOrder),
  };
  const page = draft || original;
  const { profile, items } = page;
  const patch = fields => { setDraft({ ...page, ...fields }); set({}); };
  const style = fields => patch({ profile:{ ...profile, ...fields } });
  const selected = id => items.some(i => i.monitorId === id);
  const move = (from, to) => {
    if (to < 0 || to >= items.length || from === to) return;
    const rows = [...items];
    rows.splice(to, 0, ...rows.splice(from, 1));
    patch({items:rows});
  };
  useEffect(() => {
    if (!draft) return;
    function leave(e) { e.preventDefault(); e.returnValue = true; }
    window.addEventListener("beforeunload", leave);
    return () => window.removeEventListener("beforeunload", leave);
  }, [draft]);

  async function logo(input) {
    const file = input.files[0];
    if (!file) return;
    input.value = "";
    if (!["image/png","image/jpeg","image/webp"].includes(file.type) || file.size > 200000) {
      set({ error:"Brug et PNG-, JPEG- eller WebP-logo på højst 200 kB." });
      return;
    }
    const reader = new FileReader();
    reader.onload = () => style({ logo:reader.result });
    reader.onerror = () => set({ error:"Logoet kunne ikke læses." });
    reader.readAsDataURL(file);
  }

  async function save(e) {
    e.preventDefault();
    const name = page.name.trim();
    if (name !== board.name && board.isPublished && !window.confirm("En ny adresse ændrer det delte link. Fortsæt?")) return;
    const ordered = items.map((item, index) => ({
      monitorId:item.monitorId, sortOrder:index, displayLabel:item.displayLabel?.trim() || null,
    }));
    const groups = Object.fromEntries(ordered.filter(row => profile.groups[row.monitorId]?.trim())
      .map(row => [row.monitorId, profile.groups[row.monitorId].trim()]));
    set({ busy:true });
    try {
      await api(endpoint + "/" + board.id, "PUT", {
        name, isPublished:page.isPublished, items:ordered,
        profile:{ title:profile.title?.trim() || "", color:profile.color, logo:profile.logo || null,
          domain:profile.domain?.trim() || "", groups },
      });
      await refresh();
      setDraft(null);
      set({ message:page.isPublished ? "Siden er udgivet." : "Siden er gemt og er ikke offentlig." });
    } catch (e) { set({ error:e.message }); }
  }
  async function verify() {
    set({ busy:true });
    try {
      await api(endpoint + "/" + board.id + "/verify", "POST");
      await refresh();
      set({ message:"Domænet er bekræftet." });
    } catch (e) { set({ error:e.message }); }
  }

  return <>
    <form className="builder-form" onSubmit={save} data-dirty={!!draft}>
      <fieldset className="ud-stack" disabled={feedback.busy}>
        <section className="ud-panel ud-stack">
          <h2>Navn og udseende</h2>
          <div className="ud-fields">
            <label className="ud-field">Titel<input value={profile.title || ""} maxLength={100}
              placeholder={page.name.toUpperCase()} onChange={e => style({ title:e.target.value })}/></label>
            <label className="ud-field">Adresse efter /b/<input required value={page.name} maxLength={100}
              onChange={e => patch({ name:e.target.value })}/></label>
          </div>
          <div className="ud-actions">
            <label className="ud-field">Profilfarve<input type="color" value={profile.color || profileDefaults.color} onChange={e => style({ color:e.target.value })}/></label>
            <label className="ud-field">Officielt logo, højst 200 kB<input type="file" accept="image/png,image/jpeg,image/webp" onChange={e => logo(e.target)}/></label>
            {profile.logo && <><img className="pub-logo" src={profile.logo} alt="Nuværende logo"/>
              <button type="button" onClick={() => style({ logo:null })}>Fjern logo</button></>}
          </div>
        </section>

        <section className="ud-panel ud-stack">
          <h2>Tjenester og grupper</h2>
          <p className="ud-meta">Vælg monitorer og giv dem offentlige navne. En gruppe samler tjenesterne under samme overskrift.</p>
          <div className="builder-choices">
            {monitors.map(m => <label key={m.id} className="ud-check">
              <input type="checkbox" checked={selected(m.id)} onChange={e =>
                patch({ items:e.target.checked ? [...items, { monitorId:m.id, displayLabel:"" }] : items.filter(i => i.monitorId !== m.id) })}/>
              {m.baseUrl}
            </label>)}
            {!monitors.length && <Link to="/monitors">Opret en monitor først</Link>}
          </div>
          {items.map((row,index) => {
            const id = row.monitorId;
            const source = monitors.find(m => m.id === id)?.baseUrl || "Tidligere monitor";
            return <div key={id} className="builder-item">
              <small>{source}</small>
              <label className="ud-field">Offentligt navn<input value={row.displayLabel || ""} maxLength={100}
                placeholder={"Tjeneste " + (index + 1)} onChange={e => patch({items:items.map(item => item === row ? {...row,displayLabel:e.target.value} : item)})}/></label>
              <label className="ud-field">Gruppe<input maxLength={80} value={profile.groups[id] || ""}
                placeholder="Fx Elevportalen" onChange={e => style({groups:{ ...profile.groups, [id]:e.target.value }})}/></label>
              <div className="ud-actions">
                <button type="button" aria-label={"Flyt " + source + " op"} disabled={!index} onClick={() => move(index,index-1)}><ArrowUp/></button>
                <button type="button" aria-label={"Flyt " + source + " ned"} disabled={index === items.length-1} onClick={() => move(index,index+1)}><ArrowDown/></button>
              </div>
            </div>;
          })}
        </section>

        <section className="ud-panel ud-stack">
          <h2>Eget domæne</h2>
          <label className="ud-field">Værtsnavn<input value={profile.domain || ""} placeholder="status.eksempel.dk"
            onChange={e => style({domain:e.target.value})}/></label>
          {profile.domain && <p className="ud-meta">Peg domænet på webtjenesten i Dokploy, og aktivér HTTPS. Gem siden for at få DNS-værdien.</p>}
          {profile.domain && profile.domain === board.profile?.domain && (profile.verifiedAt ?
            <strong className="ud-up">Domænet er bekræftet.</strong> :
            profile.challenge && <>
              <div>Opret en TXT-post på <code>_uptimedaddy.{profile.domain}</code> med værdien <code>{profile.challenge}</code>.</div>
              <div><button type="button" disabled={!!draft} onClick={verify}>Kontrollér DNS og HTTPS</button></div>
            </>)}
        </section>
        <div className="ud-between">
          <label className="ud-check"><input type="checkbox" checked={page.isPublished} onChange={e => patch({isPublished:e.target.checked})}/>
            Offentlig uden login</label>
          <div className="ud-actions">
            <button type="button" onClick={() => show(true)}><Eye/>Forhåndsvisning</button>
            <button className="ud-primary" disabled={!draft || !page.name.trim()}><Check/>{page.isPublished ? "Gem og udgiv" : board.isPublished ? "Afpublicér" : "Gem kladde"}</button>
          </div>
        </div>
        {feedback.error && <p className="ud-error" role="alert">{feedback.error}</p>}
        {feedback.message && <p className="ud-success" role="status">{feedback.message}</p>}
        {draft && <div><button type="button" onClick={() => {setDraft(null);set({});}}>Fortryd ændringer</button></div>}
      </fieldset>
    </form>
    {board.isPublished && <Share board={board}/>}
    <div><button className="ud-danger" disabled={feedback.busy} onClick={remove}><Trash2/>Slet statusside</button></div>
    {preview && <Preview draft={page} monitors={monitors} close={() => show(false)}/>}
  </>;
}

function Builder() {
  const list = useResource(endpoint);
  const monitors = useResource("/Monitors/mine");
  const [id, select] = useState("");
  const board = useResource(id ? endpoint + "/" + id : "");
  const [result, set] = useState({});
  const refresh = () => Promise.all([board.refresh(),list.refresh()]);
  const error = result.error || list.error || monitors.error || board.error;
  const pending = list.loading || monitors.loading || board.loading;
  async function create(e) {
    e.preventDefault();
    const name = new FormData(e.currentTarget).get("name").trim();
    set({busy:true});
    try {
      const row = await api(endpoint, "POST", { name });
      await list.refresh();
      select(String(row.id));
      set({});
    } catch (e) { set({error:e.message}); }
  }
  async function remove() {
    if (!window.confirm("Slet statussiden og dens abonnementer permanent?")) return;
    try {
      await api(endpoint + "/" + id, "DELETE");
      select("");
      await list.refresh();
      set({});
    } catch (e) { set({error:e.message}); }
  }
  return <div className="ud-stack">
    <div className="ud-between">
      <h1>Statussider</h1>
      {!!list.data?.length && <select aria-label="Vælg statusside" value={id} onChange={e => {
        if (document.querySelector(".builder-form[data-dirty=true]") && !window.confirm("Kassér dine ugemte ændringer?")) return;
        select(e.target.value);
        set({});
      }}>
        <option value="">Ny statusside</option>
        {list.data.map(b => <option key={b.id} value={b.id}>{b.name} ({b.isPublished ? "Udgivet" : "Kladde"})</option>)}
      </select>}
    </div>
    {pending && <p role="status">Indlæser…</p>}
    {error && <p className="ud-error" role="alert">{error}</p>}
    {!id && !pending && <section className="ud-panel ud-stack">
      <div className="ud-mascot-note">
        <Daddy variant="coffee"/>
        <div>
          <h2>Opret en statusside</h2>
          <p className="ud-meta">Vælg et kort navn til linket. Du kan vælge tjenester og tjekke sidens udseende, inden du udgiver.</p>
        </div>
      </div>
      <form className="ud-fields" onSubmit={create}>
        <label className="ud-field">Adresse efter /b/<input name="name" required maxLength={100} pattern=".*\S.*" placeholder="eksempel"/></label>
        <button disabled={result.busy} className="ud-primary"><Plus/>Opret kladde</button>
      </form>
    </section>}
    {id && board.data && monitors.data && <Editor key={id} board={board.data} monitors={monitors.data} refresh={refresh} remove={remove}/>}
  </div>;
}

export default function DashboardBuilderPage() {
  const { canManage } = useWorkspace();
  return canManage ? <Builder/> : <p className="ud-note">En administrator kan oprette og ændre statussider.</p>;
}
import Daddy from "../../Daddy";
