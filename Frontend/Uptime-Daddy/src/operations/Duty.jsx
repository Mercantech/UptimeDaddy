import Daddy from "../Daddy";
import { useState } from "react";
import { Bell, CalendarDays, Plus, Trash2 } from "lucide-react";
import { useWorkspace } from "../workspace";
import { registerPushWorker } from "../util/pushWorker";
import { channels, clock, isoInZone, ops, severity, useAction, useFeed } from "./shared";
import { DeliveryList } from "./IncidentDetail";
import { zones } from "./shared";

const weekday = ["Søn", "Man", "Tir", "Ons", "Tor", "Fre", "Lør"];
const targets = { duty: "Vagthavende", secondary: "Anden vagt", team: "Hele teamet", fixed: "Fast modtager" };
const without = (list, index) => list.filter((_, n) => n !== index);
const toggle = (list, value) => list.includes(value) ? list.filter(i => i !== value) : [...list, value];
const updateAt = (list, index, patch) => list.map((item, n) => n === index ? { ...item, ...patch } : item);

function Remove({ action, label }) {
  return <button aria-label={"Fjern " + label} type="button" className="ud-danger" onClick={action}><Trash2/>Fjern</button>;
}

function Member({ value, people, change }) {
  return <select aria-label="Medlem" value={value || ""} onChange={e => change(Number(e.target.value))}>
    <option value="">Vælg medlem</option>
    {Object.entries(people).map(([id,name]) => <option key={id} value={id}>{name}</option>)}
  </select>;
}

function EditPlan({ data }) {
  const [draft, setDraft] = useState(null);
  const [sub, setSub] = useState({});
  const action = useAction();
  const values = draft || { plan: data.plan, settingsVersion: data.settingsVersion, webhook: "", clearWebhook: false };
  const { plan } = values;
  const patch = p => setDraft({ ...values, plan: { ...plan, ...p } });
  const choose = (key, value) => patch({ [key]: value });
  const people = data.people;
  const options = Object.entries(severity).map(([v,name]) => <option key={v} value={v}>P{v} · {name}</option>);
  const save = async e => {
    e.preventDefault();
    const success = await action.run(() => ops("duty", "PUT",
      { ...values, version: values.settingsVersion }), "Planen er gemt. Nye hændelser følger reglerne.");
    if (success) setDraft(null);
  };
  return <form className="op-box" onSubmit={save}>
    <h2>Vagtplan og alarmer</h2>
    <div className="op-grid">
      <label>Tidszone<select value={plan.timeZone} onChange={e => choose("timeZone", e.target.value)}>
        {zones.map(z => <option key={z}>{z}</option>)}</select></label>
      <label>Første vagtdag<input required type="date" value={plan.anchor} onChange={e => choose("anchor", e.target.value)}/></label>
      <label>Dage pr. vagt<input type="number" min="1" max="365" required value={plan.rotationDays}
        onChange={e => choose("rotationDays", Number(e.target.value))}/></label>
    </div>
    <div className="op-grid">
      <label>Fra kl.<input required type="time" value={plan.start.slice(0,5)} onChange={e => choose("start", e.target.value + ":00")}/></label>
      <label>Til kl.<input required type="time" value={plan.end.slice(0,5)} onChange={e => choose("end", e.target.value + ":00")}/></label>
    </div>
    <small>Samme start og slut giver døgnvagt. Ved nattevagt gælder ugedagen for vagtens start.</small>
    <div>{[1,2,3,4,5,6,0].map(d => <label key={d} className="op-choice">
      <input type="checkbox" checked={plan.days.includes(d)} onChange={() => choose("days", toggle(plan.days,d))}/>{weekday[d]}</label>)}</div>
    <h3>Vagtrækkefølge</h3>
    {plan.rotation.map((id,i) => <div key={i} className="op-inline">
      <span>{i + 1}.</span><Member value={id} people={people} change={actor => choose("rotation", plan.rotation.map((x,j) => i === j ? actor : x))}/>
      <Remove label="vagt" action={() => choose("rotation", without(plan.rotation,i))}/>
    </div>)}
    <button type="button" onClick={() => choose("rotation", [...plan.rotation,0])}><Plus/>Tilføj vagt</button>
    <small>Hvis vagten er ubemandet, bruges arbejdsområdets ejer eller næste administrator.</small>

    <details><summary>Afløsere · {plan.overrides.length}</summary>
      <div className="op-form">
        {plan.overrides.map((o,i) => <div className="op-inline" key={i}>
          <div className="op-grow"><b>{people[o.actorId] || "Tidligere medlem"}</b><br/>
            <small>{clock(o.startsAt,plan.timeZone)} – {clock(o.endsAt,plan.timeZone)}</small></div>
          <Remove label="afløser" action={() => choose("overrides", without(plan.overrides,i))}/>
        </div>)}
        <Member people={people} value={sub.actorId} change={actorId => setSub({ ...sub, actorId })}/>
        <div className="op-grid">
          <label>Fra<input type="datetime-local" value={sub.start || ""} onChange={e => setSub({ ...sub, start:e.target.value })}/></label>
          <label>Til<input type="datetime-local" value={sub.end || ""} onChange={e => setSub({ ...sub, end:e.target.value })}/></label>
        </div>
        <button type="button" disabled={!sub.start || !sub.end || !sub.actorId} onClick={() => {
          try {
            choose("overrides", [...plan.overrides, { actorId: sub.actorId, startsAt: isoInZone(sub.start,plan.timeZone),
              endsAt: isoInZone(sub.end,plan.timeZone) }]); setSub({});
          } catch (e) { setSub({ ...sub, error:e.message }); }
        }}>Tilføj afløser</button>
        {sub.error && <p className="ud-error" role="alert">{sub.error}</p>}
      </div>
    </details>

    <details><summary>Afhængigheder · {plan.dependencies.length}</summary>
      <div className="op-form">
        <p className="op-hint">Samtidige fejl på tilknyttede monitorer samles i én sag. I kan dele den igen.</p>
        {plan.dependencies.map((d,i) => <fieldset className="op-form" key={i}>
          {["monitorId","dependsOn"].map(key => <label key={key}>{key === "monitorId" ? "Tjenesten" : "er afhængig af"}
            <select value={d[key]} required onChange={e => choose("dependencies", updateAt(plan.dependencies,i,{ [key]:Number(e.target.value) }))}>
              <option value="0">Vælg monitor</option>
              {data.monitors.map(m => <option key={m.id} value={m.id}>{m.name}</option>)}
            </select>
          </label>)}
          <Remove label="afhængighed" action={() => choose("dependencies", without(plan.dependencies,i))}/>
        </fieldset>)}
        <button type="button" disabled={data.monitors.length < 2}
          onClick={() => choose("dependencies",[...plan.dependencies,{ monitorId:0,dependsOn:0 }])}>Tilføj afhængighed</button>
      </div>
    </details>
    <details><summary>Eskalering · {plan.steps.length || "Standard"}</summary>
      <div className="op-form">
        <label>Alvorlighedsgrad ved nye fejl
          <select value={plan.severity} onChange={e => choose("severity",Number(e.target.value))}>{options}</select>
        </label>
        <p className="op-hint">Hvert trin tæller fra første alarm. Brug 0 minutter til første besked. Uden egne trin sendes e-mail og eventuelle aktiverede Discord-alarmer.</p>
        {plan.steps.map((rule,i) => {
          const change = patch => choose("steps",updateAt(plan.steps,i,patch));
          return <fieldset className="op-form" key={i}><legend>Trin {i+1}</legend>
            <div className="op-grid">
              <label>Efter minutter<input type="number" required min="0" max="10080" value={rule.minutes}
                onChange={e => change({ minutes: Number(e.target.value) })}/></label>
              <label>Gælder<select value={rule.severity} onChange={e => change({ severity: Number(e.target.value) })}>
                <option value="0">Alle sager</option>{options}</select></label>
            </div>
            <label>Modtager<select value={rule.target} onChange={e => change({ target:e.target.value })}>
              {Object.entries(targets).map(([val,label]) => <option value={val} key={val}>{label}</option>)}</select></label>
            {rule.target === "fixed" && <Member people={people} value={rule.actorId} change={actorId => change({ actorId })}/>}
            <div>{Object.entries(channels).filter(([key]) => key !== "subscribers").map(([key,label]) =>
              <label className="op-choice" key={key}><input type="checkbox" checked={rule.channels.includes(key)}
                onChange={() => change({ channels:toggle(rule.channels,key) })}/>{label}</label>)}</div>
            <Remove label="trin" action={() => choose("steps",without(plan.steps,i))}/>
          </fieldset>;
        })}
        <button type="button" onClick={() => choose("steps",[...plan.steps, {
          minutes:plan.steps.length * 5, target:"duty", severity:0, channels:["email"] }])}><Plus/>Tilføj trin</button>
      </div>
    </details>
    <details><summary>Webhook · {data.webhookEnabled ? "Tilsluttet" : "Ikke tilsluttet"}</summary>
      <div className="op-form">
        <label>Ny HTTPS-adresse<input type="url" autoComplete="off" placeholder="https://…" value={values.webhook}
          onChange={e => setDraft({ ...values, webhook:e.target.value, clearWebhook:false })}/></label>
        {data.webhookEnabled && <label className="op-choice"><input type="checkbox" checked={values.clearWebhook}
          onChange={e => setDraft({ ...values, clearWebhook:e.target.checked, webhook:"" })}/>Fjern webhook</label>}
        <small>Adressen gemmes krypteret. Brug en offentlig HTTPS-adresse med IPv4 på standardporten.</small>
      </div>
    </details>
    {action.error && <p role="alert" className="ud-error">{action.error}</p>}
    {action.notice && !draft && <p role="status" className="op-note">{action.notice}</p>}
    <div className="op-inline"><button className="ud-primary" disabled={action.working || !draft}>Gem ændringer</button>
      {draft && <button type="button" onClick={() => setDraft(null)}>Fortryd</button>}</div>
  </form>;
}

function Channels({ data }) {
  const { canManage } = useWorkspace();
  const action = useAction();
  const supported = "serviceWorker" in navigator && "PushManager" in window && "Notification" in window;
  async function device(remove) {
    if (!remove && await Notification.requestPermission() !== "granted")
      throw new Error("Giv UptimeDaddy tilladelse til notifikationer i browserens indstillinger.");
    await registerPushWorker();
    const registration = await navigator.serviceWorker.ready;
    let subscription = await registration.pushManager.getSubscription();
    if (!subscription && remove) throw new Error("Denne browser er ikke tilmeldt.");
    if (!subscription) {
      const encoded = data.publicKey.replace(/-/g, "+").replace(/_/g, "/");
      const key = Uint8Array.from(atob(encoded), c => c.charCodeAt(0));
      subscription = await registration.pushManager.subscribe({ userVisibleOnly:true, applicationServerKey:key });
    }
    const { endpoint, keys } = subscription.toJSON();
    await ops("device","POST",{ endpoint, p256dh:keys.p256dh, auth:keys.auth, remove });
    if (remove) await subscription.unsubscribe();
  }
  return <section className="op-box">
    <h2>Alarmkanaler</h2>
    <p>{data.devices} tilmeldte enheder</p>
    {!supported || !data.publicKey ? <p className="op-note">{!supported
      ? "Web Push er ikke tilgængelig i denne browser." : "Serveren mangler Web Push-nøgler. Øvrige kanaler kan stadig bruges."}</p> :
      <div className="op-inline">
        <button disabled={action.working} onClick={() => action.run(() => device(false),"Enheden er tilmeldt.")}><Bell/>Tilmeld enhed</button>
        {!!data.devices && <button disabled={action.working} onClick={() => action.run(() => device(true),"Enheden er afmeldt.")}>Afmeld enhed</button>}
      </div>}
    <p className="op-hint">Testbeskeder sendes til din konto eller til arbejdsområdets valgte integration.</p>
    <div className="op-inline">
      {(canManage ? ["email","push","discord","webhook"] : ["email","push"]).map(channel =>
        <button key={channel} disabled={action.working || (channel === "push" && (!data.publicKey || !data.devices))}
          onClick={() => action.run(() => ops("trial","POST",{channel}),"Testbeskeden er sat i kø.")}>Test {channels[channel]}</button>)}
    </div>
    {action.error && <p role="alert" className="ud-error">{action.error}</p>}
    {action.notice && <p role="status" className="op-note">{action.notice}</p>}
    {!!data.tests.length && <DeliveryList entries={data.tests.slice(0,5)}/>}
  </section>;
}

export default function Duty() {
  const [query, setQuery] = useState("");
  const [at, setAt] = useState("");
  const [level, setLevel] = useState("2");
  const [error,setError] = useState("");
  const { canManage } = useWorkspace();
  const feed = useFeed("duty" + query, 12000);
  const { data } = feed;
  const zone = data?.plan.timeZone;
  const preview = e => {
    e.preventDefault();
    try {
      setQuery("?severity=" + level + (at ? "&at=" + encodeURIComponent(isoInZone(at,zone)) : ""));
      setError("");
    } catch (err) { setError(err.message); }
  };
  return <>
    <header className="op-heading"><div><h1>Vagtplan</h1>
      <p>{zone} · {query ? "Prøvevisning" : "Aktuel vagt"}</p></div>
      {query && <button onClick={() => {setQuery(""); setAt("");}}>Vis nu</button>}</header>
    {(feed.error || error) && <p role="alert" className="ud-error">{feed.error || error}</p>}
    {!data && !feed.error && <p role="status">Henter vagtplan…</p>}
    {data && <>
      <section className="op-box">
        <div className="op-duty-lead"><Daddy variant="coffee"/><div>
        <h2>{data.people[data.primary] || "Ingen planlagt vagt"}{data.secondary && " · Anden vagt " + data.people[data.secondary]}</h2>
        <p className="op-hint">Bemanding ved vagtstart kl. {data.plan.start.slice(0,5)} frem til {data.plan.end.slice(0,5)} i lokal tid.</p>
        </div></div>
        <div className="op-week">{data.week.map(day => <div key={day.instant} className="op-day">
          <small>{new Date(day.instant).toLocaleDateString("da-DK",{ weekday:"short",day:"numeric",month:"short",timeZone:zone })}</small>
          <b className={!day.member ? "op-gap" : ""}>{data.people[day.member] || "Ubemandet"}</b>
          {day.skipped && <small>Justeret for sommertid</small>}
        </div>)}</div>
      </section>
      <div className="op-columns">
        {canManage && <EditPlan data={data}/>}
        <div className="ops">
          <section className="op-box">
            <h2>Hvem får alarmen?</h2>
            <form className="op-form" onSubmit={preview}>
              <label>Prøvetid · {zone}<input type="datetime-local" value={at} onChange={e => setAt(e.target.value)}/></label>
              <label>Alvorlighed<select value={level} onChange={e => setLevel(e.target.value)}>
                {Object.entries(severity).map(([v,text]) => <option key={v} value={v}>P{v} · {text}</option>)}
              </select></label>
              <button><CalendarDays/>Afprøv gemte regler</button>
            </form>
            <small>Prøvevisningen sender ingen beskeder.</small>
            {feed.preview ? <p role="status">Beregner bemanding…</p> : !feed.error && data.results.map((step,i) => <div className="op-line" key={i}>
              <small>{clock(step.when,zone)} · {step.channels.map(c => channels[c]).join(" · ")}</small>
              <strong>{step.recipients.map(id => data.people[id]).join(", ") || "Ingen modtager"}</strong>
            </div>)}
          </section>
          <Channels data={data}/>
        </div>
      </div>
    </>}
  </>;
}
