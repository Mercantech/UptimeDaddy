import { useEffect, useRef, useState } from "react";
import { ArrowRightLeft, X } from "lucide-react";
import { Link } from "react-router-dom";
import { api } from "./util/api";
import { useWorkspace } from "./workspace";

const rowsOf = value => Array.isArray(value) ? value : [];
const heartbeatNote = "Opret en ny nøgle til hvert kopieret heartbeat i det nye arbejdsområde, og opdatér jobbet.";

function Impact({ preview, monitors, selected, copy }) {
  const ids = new Set(selected);
  const names = new Map(monitors.map(m => [m.id, m.baseUrl]));
  const label = id => names.get(id) || "Monitor #" + id;
  const dependencies = rowsOf(preview?.dependencies).filter(d => ids.has(d.monitorId) || ids.has(d.dependsOn));
  const cases = rowsOf(preview?.incidents).filter(c => rowsOf(c.monitorIds).some(id => ids.has(id)));
  const hasHeartbeat = monitors.some(m => ids.has(m.id) && rowsOf(m.paths).some(p => p.checkType === "heartbeat"));
  return <section className="ud-panel ud-stack" aria-label="Konsekvenser" aria-live="polite">
    <div>
      <h3>Åbne sager ({cases.length})</h3>
      {cases.map(c => <div key={c.id} className="ud-row">
        <span>#{c.id} · {c.monitorIds.filter(id=>ids.has(id)).map(label).join(", ")}</span>
        <small>{copy ? "Bliver hos afsenderen" : c.monitorIds.every(id=>ids.has(id))
          ? "Hele sagen følger med" : "Sagen deles. Kun de valgte tjenester flyttes."}</small>
      </div>)}
      {!copy && cases.length > 0 && <small>Modtageren skal acceptere. Afsenderen har ansvaret indtil da.</small>}
    </div>
    <div>
      <h3>Afhængigheder ({dependencies.length})</h3>
      {dependencies.map(d => <p key={d.monitorId + "-" + d.dependsOn}>
        {label(d.monitorId)} afhænger af {label(d.dependsOn)}.
      </p>)}
      {dependencies.length > 0 && <small>{copy ? "De oprindelige afhængigheder bliver hos afsenderen." :
        "Disse afhængigheder fjernes ved flytningen."} Opret relevante forbindelser igen i modtagerens vagtplan.</small>}
    </div>
    <p>Modtagerens egne alarmregler gælder. Modtagerlister og integrationer bliver hos afsenderen.</p>
    {copy && hasHeartbeat && <p className="ud-note">{heartbeatNote}</p>}
  </section>;
}

export default function TransferDialog({ monitor, onClose, onDone }) {
  const { workspaces, workspace } = useWorkspace();
  const targets = workspaces.filter(w => w.id !== workspace.id && w.role !== "viewer");
  const [target, setTarget] = useState(targets[0]?.id);
  const [copy,setCopy] = useState(false);
  const [monitors,setMonitors] = useState([]);
  const [selected,setSelected] = useState([monitor.id]);
  const [boards,setBoards] = useState(null);
  const [preview,setPreview] = useState(null);
  const [allowed,setAllowed] = useState([]);
  const [error,setError] = useState("");
  const [busy,setBusy] = useState(false);
  const [message,setMessage] = useState("");
  const ref = useRef(null);
  useEffect(() => {
    ref.current.showModal();
    const dialog = ref.current;
    let live = true;
    Promise.all([api("/Monitors/mine"), api("/dashboard-boards").then(rows =>
      Promise.all(rowsOf(rows).map(row => api("/dashboard-boards/"+row.id)))), api("/transfers/preview")])
      .then(([list,pages,impact]) => {
        if(live) {
          setMonitors(rowsOf(list));
          setBoards(pages.filter(b=>Array.isArray(b?.items)));
          setPreview(impact);
        }
      })
      .catch(e=>{ if(live) setError(e.message); });
    return () => { live=false; dialog.close(); };
  },[]);
  const affected = (boards || []).filter(b=>b.items.some(i=>selected.includes(i.monitorId)));
  const whole = affected.filter(b=>b.items.every(i=>selected.includes(i.monitorId)));
  const mixed = affected.filter(b=>!whole.includes(b));
  const toggle = (list,id) => list.includes(id) ? list.filter(i=>i!==id):[...list,id];
  async function submit(e){
    e.preventDefault(); setBusy(true);setError("");
    try {
      const row = await api("/transfers","POST",{targetId:target,monitorIds:selected,copy,
        boardIds:copy ? []:whole.map(b=>b.id),detachIds:copy ? []:mixed.map(b=>b.id)});
      setMessage(row.status==="pending" ? "Afventer accept under Arbejdsområde hos modtageren. Overvågning og alarmer fortsætter her." :
        copy ? "Kopien er oprettet. Kontrollér alarmreglerne i det nye arbejdsområde." : "Overdragelsen er gennemført med historik.");
    } catch (e) {setError(e.message);}
    finally {setBusy(false);}
  }
  return <dialog ref={ref} aria-labelledby="transfer-title" onCancel={()=>message?onDone():onClose()}
    style={{width:"min(540px,94vw)",border:"1px solid var(--stroke)",borderRadius:"16px",padding:"1.4rem",color:"var(--ink)",background:"var(--bg)"}}>
    <div className="ud-row" style={{justifyContent:"space-between"}}><h2 id="transfer-title">Flyt eller kopiér</h2>
      <button type="button" aria-label="Luk" onClick={message?onDone:onClose}><X size={16}/></button></div>
    {message ? <><p role="status">{message}</p><button className="ud-primary" onClick={onDone}>Færdig</button></> :
    !targets.length ? <p>Opret eller tilmeld dig et andet arbejdsområde først.</p> :
    <form className="ud-stack" style={{marginTop:"1rem",overflowWrap:"anywhere"}} onSubmit={submit}>
      <div className="ud-row">{[false,true].map(c=><button type="button" key={String(c)} aria-pressed={copy===c}
        className={copy===c?"ud-primary":""} onClick={()=>setCopy(c)}>{c?"Kopiér opsætning":"Flyt med historik"}</button>)}</div>
      <label>Modtager <select style={{width:"100%"}} value={target} onChange={e=>setTarget(Number(e.target.value))}>
        {targets.map(w=><option key={w.id} value={w.id}>{w.name}</option>)}</select></label>
      <div style={{maxHeight:180,overflowY:"auto",overflowWrap:"anywhere"}}>{monitors.map(m=><label key={m.id} style={{display:"block",paddingBlock:4}}>
        <input type="checkbox" checked={selected.includes(m.id)} disabled={m.id===monitor.id}
          onChange={()=>{setSelected(toggle(selected,m.id));setAllowed([]);}}/> {m.baseUrl}</label>)}</div>
      {boards ? <Impact preview={preview} monitors={monitors} selected={selected} copy={copy}/> :
        !error && <p role="status">Henter afhængigheder og åbne sager…</p>}
      {copy?<p>Originalen fortsætter her. Kopien starter uden historik, statussider og abonnenter.</p>:
        <>
          {whole.map(b=><div key={b.id}>»{b.name}« følger med, inklusive link og abonnementer.</div>)}
          {mixed.map(b=><label key={b.id}><input type="checkbox" checked={allowed.includes(b.id)} required
            onChange={()=>setAllowed(toggle(allowed,b.id))}/> Fjern de valgte tjenester fra »{b.name}« og afmeld deres abonnenter. Vælg alle sidens monitorer for at flytte hele siden.</label>)}</>}
      {error && <div role="alert" className="ud-error">{error}</div>}
      <button type="submit" className="ud-primary" disabled={busy || !boards}><ArrowRightLeft size={16}/> {copy?"Opret kopi":"Bekræft flytning"}</button>
    </form>}
  </dialog>;
}

export function PendingTransfers(){
  const {workspace}=useWorkspace();
  const [items,setItems]=useState([]),[error,setError]=useState(""),[busy,setBusy]=useState(false);
  useEffect(()=>{
    let live=true;
    function load(){api("/transfers").then(rows=>{if(live){setItems(rowsOf(rows));setError("");}}).catch(e=>{if(live)setError(e.message);});}
    load();const timer=setInterval(load,30000);
    return ()=>{live=false;clearInterval(timer);};
  },[workspace.id]);
  async function decide(id,accept){
    setError("");setBusy(true);
    try{await api("/transfers/"+id,"POST",{accept});setItems(rows=>rows.filter(r=>r.id!==id));window.dispatchEvent(new Event("uptime:operations"));}
    catch(e){setError(e.message);}finally{setBusy(false);}
  }
  if(!items.length&&!error)return null;
  return <section className="ud-panel ud-stack"><h2>Afventende overdragelser</h2>
    {items.map(row=><article key={row.id}><strong>{row.copy?"Kopi":"Flytning"} {row.incoming?"fra":"til"} {row.other}</strong>
      <p>{rowsOf(row.monitors).join(", ")}</p>
      <p>Statussider ({row.boards ?? 0}) · Åbne sager ({row.openIncidents ?? 0}) · Afhængigheder ({row.dependencyCount ?? 0})</p>
      {row.copy ? <p>Sager og historik bliver hos afsenderen. {heartbeatNote}</p> :
        row.openIncidents > 0 && <p>Ved accept overtager modtageren sagerne for de flyttede tjenester. Delte sager opdeles.</p>}
      {row.dependencyCount > 0 && <p>Afhængigheder skal oprettes igen i modtagerens vagtplan.</p>}
      <p>{row.incoming ? <>Dine egne alarmregler gælder efter accept. <Link to="/on-call">Se vagtplan og alarmer</Link></> :
        "Modtagerens egne alarmregler gælder efter accept."}</p>
      <div className="ud-row">{row.incoming&&<button className="ud-primary" disabled={busy} onClick={()=>decide(row.id,true)}>Acceptér</button>}
        <button disabled={busy} onClick={()=>decide(row.id,false)}>{row.incoming?"Afvis":"Annullér"}</button></div></article>)}
    {error&&<p role="alert">{error}</p>}</section>;
}
