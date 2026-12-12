import { useEffect, useState } from "react";
import { useLocation, useParams, useSearchParams } from "react-router-dom";
import { Bell, CalendarDays, CircleAlert, CircleCheck, CircleHelp, Wrench } from "lucide-react";
import Daddy from "../../Daddy";
import { Band } from "../../MonitorStatus";
import { percent } from "../../util/percent";
import { api } from "../../util/api";
import { useResource } from "../../util/useResource";
import "./publicBoard.css";

const endpoint = "/public/boards/";
const periods = { 24: "24 timer", 168: "7 dage", 720: "30 dage" };
const states = {
  up: [CircleCheck, "I drift", "Alle tjenester i drift"],
  down: [CircleAlert, "Nede", "Driftsforstyrrelser"],
  maintenance: [Wrench, "Vedligehold", "Planlagt vedligeholdelse"],
  unknown: [CircleHelp, "Ukendt", "Afventer målinger"],
  empty: [CircleHelp, "Ingen overvågning", "Ingen overvågning"],
};
const date = value => value ? new Date(value).toLocaleString("da-DK", { dateStyle: "medium", timeStyle: "short" }) : "";
const titleOf = data => data.title?.trim() || data.name?.toUpperCase() || "Driftsstatus";

function Status({ status, overall = false }) {
  const [Icon, compact, heading] = states[status] || states.unknown;
  return <span className={"pub-state pub-" + status}><Icon/>{overall ? heading : compact}</span>;
}

// Del kun visningsnavne og godkendte oplysninger med statusvisningen, også ved forhåndsvisning.
export function PublicStatus({ data, hours, controls, footer }) {
  const groups = new Map();
  for (const item of data.items) {
    const group = item.group || "Tjenester";
    if (!groups.has(group)) groups.set(group, []);
    groups.get(group).push(item);
  }
  const names = ids => data.items.filter(item => ids?.includes(item.monitorId))
    .map(item => item.displayLabel).filter(Boolean).join(", ");
  const color = /^#[0-9a-f]{6}$/i.test(data.color) ? data.color : "var(--strong)";
  const logo = /^data:image\/(png|jpeg|webp);base64,/i.test(data.logo) && data.logo;
  return <article className="public-status" style={{ "--brand-color":color }}>
    <header className="pub-top">
      {logo ? <img src={logo} className="pub-logo" alt=""/> : <Daddy variant="king" className="pub-daddy"/>}
      <div className="pub-titles">
        <h1>{titleOf(data)}</h1>
        {data.updatedAt && <small>Opdateret {date(data.updatedAt)}</small>}
      </div>
    </header>
    <div className="pub-overall">
      <div>
        <Status status={data.status} overall/>
        {!data.items.length && <p className="pub-empty">Her kan du følge driften, så snart den første tjeneste er tilføjet.</p>}
      </div>
      {data.items.length > 0 && controls}
    </div>
    {[...groups].map(([group, rows]) => <section key={group} className="pub-group">
      <h2>{group}</h2>
      {rows.map(item => <details className="pub-service" key={item.monitorId}>
        <summary>
          <strong>{item.displayLabel || "Tjeneste"}</strong>
          <Status status={item.status}/>
          <Band summary={item.rollup} hours={hours}/>
          <span className="pub-value">{percent(item.rollup.uptimePercent)}</span>
        </summary>
        <div className="pub-metrics">
          <span>Faktisk oppetid <b>{percent(item.rollup.uptimePercent)}</b></span>
          <span>Justeret oppetid <b>{percent(item.rollup.adjustedUptimePercent)}</b></span>
          <span>Datadækning <b>{percent(item.rollup.coveragePercent)}</b></span>
        </div>
      </details>)}
    </section>)}
    {data.items.length > 0 && <p className="pub-help">Oppetid for de seneste {periods[hours]}. Åbn en tjeneste for at se dækning og oppetid uden planlagt vedligeholdelse.</p>}
    {data.maintenance?.length > 0 && <section className="pub-group">
      <h2>Vedligeholdelse</h2>
      {data.maintenance.map((item, index) => <div key={index} className="pub-entry">
        <strong className="ud-actions"><CalendarDays/>{item.title}</strong>
        <small>{date(item.startsAt)} – {date(item.endsAt)} {names([item.monitorId])}</small>
        <p>{item.description}</p>
      </div>)}
    </section>}
    {data.incidents?.length > 0 && <section className="pub-group">
      <h2>Driftsmeddelelser</h2>
      {data.incidents.map((issue, index) => <article key={index} className="pub-entry">
        <h3>{names(issue.monitorIds) || "Driftsmeddelelse"}</h3>
        {issue.resolvedAt && <strong className="ud-up">Genoprettet {date(issue.resolvedAt)}</strong>}
        {issue.entries?.map((row, i) => <div key={i}>
          <small>{date(row.createdAt)}</small><p>{row.message}</p>
        </div>)}
      </article>)}
    </section>}
    {footer}
    <footer className={logo ? "pub-signature" : undefined}>
      {logo && <Daddy variant="coffee" className="pub-daddy"/>}
      <span>Driftsstatus fra <strong>UptimeDaddy</strong></span>
    </footer>
  </article>;
}

function Subscription({ boardId, items }) {
  const [result, set] = useState({});
  async function submit(e) {
    e.preventDefault();
    const form = new FormData(e.currentTarget);
    set({ busy:true });
    try {
      await api(endpoint + encodeURIComponent(boardId) + "/subscribe", "POST",
        { email:form.get("email").trim(), monitorId:Number(form.get("monitorId")) }, { withAuth:false });
      set({ message:"Tjek din indbakke, og bekræft tilmeldingen i den mail, du modtager." });
    } catch (e) { set({ error:e.message }); }
  }
  return <section className="pub-group ud-stack">
    <h2>Få besked om en tjeneste</h2>
    <form className="ud-fields" onSubmit={submit}>
      <label className="ud-field">Tjeneste<select name="monitorId" required>
        {items.map(item => <option value={item.monitorId} key={item.monitorId}>{item.displayLabel}</option>)}
      </select></label>
      <label className="ud-field">Din e-mail<input type="email" name="email" autoComplete="email" required maxLength={254}/></label>
      <button className="ud-primary" disabled={result.busy}><Bell/>Tilmeld</button>
    </form>
    {result.error && <p role="alert" className="ud-error">{result.error}</p>}
    {result.message && <p role="status" className="ud-success">{result.message}</p>}
  </section>;
}

function MailAction({ kind, token }) {
  const [result, set] = useState({});
  const confirm = kind === "confirm";
  async function apply() {
    set({ busy:true });
    try {
      await api(endpoint + kind, "POST", { token }, { withAuth:false });
      history.replaceState(history.state, "", location.pathname + location.search);
      set({ message:confirm ? "Du er nu tilmeldt." : "Du er nu afmeldt." });
    } catch (e) { set({ error:e.message }); }
  }
  return <main className="ud-entry">
    <section>
      <div className="pub-signature">
        <Daddy variant="coffee" className="pub-daddy"/>
        <span className="ud-brand">UptimeDaddy</span>
      </div>
      <h1>{confirm ? "Bekræft tilmelding" : "Afmeld beskeder"}</h1>
      {result.message ? <p className="ud-success" role="status">{result.message}</p> :
        <button className="ud-primary" disabled={result.busy} onClick={apply}>{confirm ? "Ja, send mig beskeder" : "Ja, afmeld mig"}</button>}
      {result.error && <p role="alert" className="ud-error">{result.error}</p>}
      <a href={location.pathname}>Gå til statussiden</a>
    </section>
  </main>;
}

function Board({ boardId }) {
  const [params, setParams] = useSearchParams();
  const hours = Object.hasOwn(periods, params.get("hours")) ? Number(params.get("hours")) : 24;
  const { data:response, loading, error, refresh } = useResource(endpoint + encodeURIComponent(boardId) + "?hours=" + hours,
    true, false, false);
  const data = Array.isArray(response?.items) ? response : null;
  useEffect(() => {
    document.title = data ? titleOf(data) + " – Driftsstatus" : "Driftsstatus";
  }, [data]);
  if (loading) return <main className="pub-page"><p role="status">Henter driftsstatus…</p></main>;
  if (!data) return <main className="pub-page pub-fallback">
    <Daddy variant="king" className="pub-daddy"/>
    <div role="alert">
      <h1>Statussiden er ikke tilgængelig.</h1>
      <p>Kontrollér linket eller prøv igen.</p>
    </div>
    <button className="ud-primary" onClick={refresh}>Hent igen</button>
  </main>;
  return <main className="pub-page">
    {error && <div className="ud-error" role="alert">
      Opdateringen mislykkedes. Viser senest kendte status.
      <button onClick={refresh}>Hent igen</button>
    </div>}
    <PublicStatus data={data} hours={hours}
      controls={<label className="ud-actions">Historik
        <select value={hours} onChange={event => setParams({ hours:event.target.value }, {replace:true})}>
          {Object.entries(periods).map(([h, label]) => <option key={h} value={h}>{label}</option>)}
        </select>
      </label>}
      footer={data.subscriptionsEnabled && data.items.length > 0 && <Subscription boardId={boardId} items={data.items}/>}/>
  </main>;
}

export default function PublicBoardPage() {
  const { boardId = "by-domain" } = useParams();
  const { hash } = useLocation();
  const params = new URLSearchParams(hash.slice(1));
  for (const kind of ["confirm","unsubscribe"]) {
    if (params.get(kind)) return <MailAction key={hash} kind={kind} token={params.get(kind)}/>;
  }
  return <Board key={boardId} boardId={boardId}/>;
}
