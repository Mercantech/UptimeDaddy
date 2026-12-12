import Daddy from "../Daddy";
import { useState } from "react";
import { CalendarClock } from "lucide-react";
import { useWorkspace } from "../workspace";
import { asLocal, clock, isoInZone, ops, useAction, useFeed, zones } from "./shared";

function WindowForm({ monitors, action }) {
  const [zone, setZone] = useState("Europe/Copenhagen");
  const [ids, setIds] = useState([]);
  const [now] = useState(() => Date.now());
  const handle = async event => {
    event.preventDefault();
    const form = event.currentTarget;
    const values = Object.fromEntries(new FormData(form));
    const ok = await action.run(() => ops("maintenance", "POST", {
      ...values, timeZone: zone, monitorIds: ids,
      startsAt: isoInZone(values.startsAt, zone), endsAt: isoInZone(values.endsAt, zone)
    }), "Vedligeholdelsen er planlagt.");
    if (ok) { form.reset(); setIds([]); }
  };
  return <form className="op-box" onSubmit={handle}>
    <h2>Planlæg et tidsrum</h2>
    <p className="op-hint">Titel og beskrivelse vises på statussider og sendes til berørte abonnenter.</p>
    <label>Offentlig titel<input name="title" placeholder="Opdatering af login" maxLength="160" required/></label>
    <label>Offentlig beskrivelse<textarea rows="3" name="description" placeholder="Hvordan påvirkes brugerne?" maxLength="2500"/></label>
    <label>Tidszone<select value={zone} onChange={e => setZone(e.target.value)}>
      {zones.map(z => <option key={z}>{z}</option>)}</select></label>
    <div className="op-grid">
      <label>Start<input required type="datetime-local" name="startsAt" defaultValue={asLocal(new Date(now + 3600000), zone)}/></label>
      <label>Slut<input required type="datetime-local" name="endsAt" defaultValue={asLocal(new Date(now + 7200000), zone)}/></label>
    </div>
    <fieldset><legend>Berørte tjenester</legend>
      {monitors.map(m => <label className="op-choice" key={m.id}><input type="checkbox" checked={ids.includes(m.id)}
        onChange={e => setIds(e.target.checked ? [...ids, m.id] : ids.filter(id => id !== m.id))}/>{m.name}</label>)}
      {!monitors.length && <small>Opret en monitor først.</small>}
    </fieldset>
    <p className="op-note">Nye alarmer for {ids.length} valgte tjenester sættes på pause. Målinger og igangværende hændelser fortsætter.</p>
    <button className="ud-primary" disabled={action.working || !ids.length}><CalendarClock/>Planlæg og orientér</button>
  </form>;
}

export default function Maintenance() {
  const { canManage } = useWorkspace();
  const { data, error, at } = useFeed("maintenance");
  const action = useAction();
  const now = at?.getTime();
  const windows = [...(data?.windows || [])].sort((a,b) => {
    const rank = item => item.cancelledAt || Date.parse(item.endsAt) < now && (!item.overrunAt || item.restoredAt) ? 1 : 0;
    return rank(a) - rank(b) || (Date.parse(a.startsAt) - Date.parse(b.startsAt)) * (rank(a) ? -1 : 1);
  });
  return <>
    <header className="op-heading"><div><h1>Vedligeholdelse</h1>
      <p>Planlagte perioder udelades kun fra den justerede oppetid.</p></div></header>
    {(error || action.error) && <p className="ud-error" role="alert">{error || action.error}</p>}
    {action.notice && <p className="op-note" role="status">{action.notice}</p>}
    {!data && !error && <p role="status">Henter kalender…</p>}
    {data && <div className={canManage ? "op-columns" : "ops"}>
      <section className="op-box">
        <h2>Kalender</h2>
        {!windows.length && <p className="op-empty"><Daddy variant="coffee"/>Der er ingen vedligeholdelse i kalenderen.</p>}
        {windows.map(item => {
          const overdue = item.overrunAt && !item.restoredAt;
          const future = Date.parse(item.endsAt) > now && !item.cancelledAt;
          const status = overdue ? "Nede efter vedligeholdelse" : item.waitingForData ? "Afventer måling" :
            item.cancelledAt ? "Aflyst" : !future ? "Afsluttet" : Date.parse(item.startsAt) <= now ? "I gang" : "Planlagt";
          return <article className="op-line" key={item.id}>
            <div className="op-inline"><strong className="op-grow">{item.title}</strong>
              <span className={"op-state " + (overdue ? "" : "waiting")}>{status}</span></div>
            <p>{data.monitors.find(m => m.id === item.monitorId)?.name || "Tidligere monitor"}</p>
            <small>{clock(item.startsAt, item.timeZone)} – {clock(item.endsAt, item.timeZone)} · {item.timeZone}</small>
            <p>{item.description}</p>
            {canManage && future && <button className="ud-danger" disabled={action.working} onClick={() => {
              if (window.confirm("Aflys vedligeholdelsen og orientér abonnenterne?"))
                action.run(() => ops("maintenance/" + item.id, "DELETE"), "Vedligeholdelse aflyst.");
            }}>Aflys</button>}
          </article>;
        })}
      </section>
      {canManage && <WindowForm monitors={data.monitors} action={action}/>}
    </div>}
  </>;
}
