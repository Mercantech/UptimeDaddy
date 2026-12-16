import Daddy from "./Daddy";
import { Band, MonitorIcon, State } from "./MonitorStatus";
import { percent } from "./util/percent";
import { lazy, useState } from "react";
import { Link, useNavigate, useOutletContext, useParams, useSearchParams } from "react-router-dom";
import {
  ChevronRight, CircleCheck, Filter, Plus, RefreshCw, Search, TriangleAlert, Wrench, CircleHelp,
} from "lucide-react";
import { useWorkspace } from "./workspace";
import { useResource } from "./util/useResource";
import { OperationsSummary } from "./operations/OperationsPage";
import "./monitors.css";

const MonitorEditor = lazy(() => import("./checks/MonitorEditor"));
const MonitorDetails = lazy(() => import("./MonitorDetails"));

function clock(value) {
  return value?.toLocaleTimeString("da-DK", { hour: "2-digit", minute: "2-digit", second: "2-digit" });
}

function Period({ hours, setHours }) {
  return <div className="ud-period" role="group" aria-label="Periode for oppetid">
    {[24,168,720].map(h => <button key={h} aria-pressed={hours === h} onClick={() => setHours(h)}>
      {h === 24 ? "24 timer" : (h / 24) + " dage"}
    </button>)}
  </div>;
}

function MonitorList({ rows, hours, search }) {
  return <section className="ud-monitors" aria-label="Monitorer">
    <div className="ud-service ud-head">
      <span>Monitor</span><span>Status</span><span className="ud-strip">Historik</span>
      <span className="ud-ms">Svartid</span><span>Oppetid</span><span className="ud-adj">Justeret</span><span className="ud-cover">Dækning</span><span/>
    </div>
    {rows.map(m => {
      const summary = m.rollup;
      const failed = m.paths.find(path => path.isUp === false);
      const reason = failed?.latestMeasurement?.errorReason;
      const description = failed ? [failed.displayLabel || failed.path, reason || (failed.latestStatusCode ? "HTTP " + failed.latestStatusCode : "Fejl")].filter(Boolean).join(" – ") : null;
      return <Link key={m.id} className="ud-service" to={"/monitors/" + m.id + search} state={{ from: location.pathname + search }}>
        <span className="ud-svc-name">
          <strong>{m.hasFavicon && <MonitorIcon id={m.id}/>}{m.baseUrl}</strong>
          {description && <small className="ud-down">{description}</small>}
          {m.sslWarning && <small className="ud-maint"><TriangleAlert/> Certifikatet udløber snart</small>}
        </span>
        <State summary={summary}/>
        <span className="ud-strip"><Band summary={summary} hours={hours}/></span>
        <span className="ud-ms">{summary.latestTotalTimeMs == null || summary.isUp == null ? "—" : Math.round(summary.latestTotalTimeMs) + " ms"}</span>
        <span>{percent(summary.uptimePercent)}</span>
        <span className="ud-adj">{percent(summary.adjustedUptimePercent)}</span>
        <span className="ud-cover">{percent(summary.coveragePercent)}</span><ChevronRight/>
      </Link>;
    })}
    {!rows.length && <div className="ud-mascot-note"><Daddy variant="coffee"/><p>Jeg fandt ingen monitorer, der matcher dit filter.</p></div>}
    <details className="ud-key">
      <summary>Sådan beregnes oppetid</summary>
      <p>Oppetid er andelen af den målte tid, hvor alle tjek var i drift. Justeret oppetid udelader planlagt vedligehold. Dækningen viser, hvor meget af perioden der findes data for.</p>
      <p>Grøn viser drift, rød viser fejl, og grå viser manglende data. Åbn en monitor for at se alle målinger.</p>
    </details>
  </section>;
}

function Watch({ monitors, operations, stale }) {
  // A stale or incomplete response must never produce an all-clear.
  if (!monitors.length || stale || operations.error || operations.loading || operations.alerts.length) return null;
  const down = monitors.filter(m => !m.rollup.maintenanceNow && m.rollup.isUp === false).length;
  const planned = monitors.some(m => m.rollup.maintenanceNow);
  const missing = monitors.some(m => !m.rollup.maintenanceNow && !m.rollup.pausedNow && m.rollup.isUp == null);
  const paused = monitors.filter(m => m.rollup.pausedNow).length;
  const [Icon, title, detail, tone] = down
    ? [TriangleAlert, "Driftsforstyrrelser", "Jeg har markeret de tjenester, der fejler, øverst på listen.", "down"]
    : planned ? [Wrench, "Vedligeholdelse i gang", "Jeg fortsætter med at måle, mens arbejdet står på.", "planned"]
    : missing ? [CircleHelp, "Jeg mangler målinger", "En ukendt status betyder, at jeg mangler et aktuelt svar.", "waiting"]
    : paused ? [CircleHelp, "Overvågning på pause", `${paused} af ${monitors.length} monitorer er sat på pause.`, "waiting"]
    : [CircleCheck, "Alle tjenester i drift", "Kaffen er varm. Jeg holder øje.", "good"];
  return <section className={"ud-watch ud-watch-" + tone}>
    <Daddy variant="king"/>
    <div><h2><Icon/>{title}</h2><p>{detail}</p></div>
  </section>;
}

function Overview({ monitors, operations, stale }) {
  const up = monitors.filter(m => m.rollup.isUp === true).length;
  const cases = operations.alerts?.length;
  return <>
    <OperationsSummary operations={operations}/>
    <Watch monitors={monitors} operations={operations} stale={stale}/>
    <div className="ud-stats">
      <Link to="/monitors"><small>I drift nu</small><strong>{up} af {monitors.length}</strong></Link>
      <Link to="/incidents"><small>Aktive sager</small><strong>{operations.loading || operations.error ? "—" : cases ?? "—"}</strong></Link>
      <Link to="/on-call"><small>På vagt</small><strong>{operations.loading || operations.error ? "—" : operations.onCall || "Ingen"}</strong></Link>
    </div>
  </>;
}

export default function App({ list = false }) {
  const { workspace, canEdit } = useWorkspace();
  const operations = useOutletContext();
  const { monitorId } = useParams();
  const navigate = useNavigate();
  const [params, setParams] = useSearchParams();
  const hours = [168,720].includes(Number(params.get("hours"))) ? Number(params.get("hours")) : 24;
  const query = params.get("q") || "";
  const faults = params.has("faults");
  const [editing, setEditing] = useState(null);
  const path = monitorId ? "/Monitors/" + encodeURIComponent(monitorId) : "/Monitors/dashboard";
  const { data, updated, error, loading, refresh } = useResource(path + "?hours=" + hours, true);
  const monitors = Array.isArray(data) ? data : [];
  const search = params.size ? "?" + params.toString() : "";
  function change(key, value) {
    const next = new URLSearchParams(params);
    if (value) next.set(key, value);
    else next.delete(key);
    setParams(next, { replace: true, state: history.state?.usr });
  }

  const rows = monitors.filter(m =>
    (!faults || m.rollup.isUp === false) &&
    [m.baseUrl, ...m.paths.flatMap(p => [p.path, p.displayLabel, p.checkType])].some(
      text => text?.toLowerCase().includes(query.trim().toLowerCase())
    )
  ).sort((a,b) => Number(a.rollup.isUp !== false) - Number(b.rollup.isUp !== false));

  const newButton = canEdit && <button className="ud-primary" onClick={() => setEditing({ monitor: null })}><Plus/>Ny monitor</button>;
  const period = <Period hours={hours} setHours={value => change("hours", value)}/>;
  const update = () => { void refresh(); void operations.refresh(); };

  return <>
    {!monitorId && <div className="ud-titleline">
      <h1>{list ? "Monitorer" : "Driftsoverblik"}</h1>
      <div className="ud-actions">
        <small>{workspace.name}{updated && " kl. " + clock(updated)}</small>
        <button className="ud-plain ud-refresh" title="Opdatér" aria-label="Opdatér" onClick={update}><RefreshCw/></button>
        {list && newButton}
      </div>
    </div>}
    {error && <div role="alert" className="ud-error">
      {updated ? "Viser senest kendte data kl. " + clock(updated) + ". " : ""}{error}
      {monitorId && <Link to="/monitors">Alle monitorer</Link>}<button onClick={update}>Prøv igen</button>
    </div>}
    {loading && <p role="status">Henter målinger…</p>}
    {monitorId && data && <MonitorDetails monitor={data} period={period} hours={hours} search={search}
      onEdit={() => setEditing({ monitor: data })} onChange={update}/>}
    {!monitorId && data && <>
      {!list && <Overview monitors={monitors} operations={operations} stale={!!error}/>}
      {monitors.length ? <>
        <div className="ud-toolbar">
          {period}
          <div className="ud-actions">
            <label className="ud-filter">
              <Search/>
              <input aria-label="Søg i monitorer" type="search" value={query} placeholder="Søg i monitorer" onChange={e => change("q", e.target.value)}/>
            </label>
            <button aria-pressed={faults} className="ud-faults" onClick={() => change("faults", !faults && 1)}><Filter/>Kun fejl</button>
          </div>
        </div>
        <MonitorList rows={rows} hours={hours} search={search}/>
      </> : <section className="ud-empty">
        <Daddy variant="desk" alt="UptimeDaddy ved sin overvågningsskærm"/>
        <h2>Ingen monitorer endnu</h2>
        <p>{canEdit ? "Hvad skal jeg holde øje med? Tilføj dit første website, API eller job." : "Når dit team har oprettet en monitor, kan du følge den her."}</p>
        {!list && newButton}
      </section>}
    </>}
    {canEdit && editing && <MonitorEditor monitor={editing.monitor} onClose={() => setEditing(null)}
      onSaved={saved => {
        setEditing(null);
        if (!editing.monitor && saved?.id) navigate("/monitors/" + saved.id);
        else update();
      }}/>}
  </>;
}
