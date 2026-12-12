import { useState } from "react";
import { Link, useLocation, useNavigate, useSearchParams } from "react-router-dom";
import { ArrowLeft, ArrowRightLeft, Pencil, ShieldCheck, Trash2 } from "lucide-react";
import { api } from "./util/api";
import { useResource } from "./util/useResource";
import { useWorkspace } from "./workspace";
import { Band, State } from "./MonitorStatus";
import { percent } from "./util/percent";
import { formatIntervalSeconds } from "./util/durationFormat";
import TransferDialog from "./TransferDialog";
import StackedTimingChart from "./atoms/graphs/stackedTimingChart";

const date = value => value ? new Date(value).toLocaleString("da-DK", { dateStyle: "short", timeStyle: "medium" }) : "—";
const ms = value => value == null ? "—" : value.toLocaleString("da-DK", { maximumFractionDigits: 2 }) + " ms";

function Numbers({ stats }) {
  return <dl className="ud-numbers">
    <div><dt>Faktisk oppetid</dt><dd>{percent(stats.uptimePercent)}</dd></div>
    <div><dt>Justeret oppetid</dt><dd>{percent(stats.adjustedUptimePercent)}</dd></div>
    <div><dt>Datadækning</dt><dd>{percent(stats.coveragePercent)}</dd></div>
    <div><dt>Nedetid</dt><dd>{stats.downtimeSeconds == null ? "—" : formatIntervalSeconds(stats.downtimeSeconds)}</dd></div>
  </dl>;
}

function Subscription({ pathId }) {
  const url = "/discord/paths/" + pathId + "/notifications";
  const { data, error, loading } = useResource(url);
  const [result, setResult] = useState({});
  async function save(e) {
    e.preventDefault();
    const form = new FormData(e.currentTarget);
    setResult({ busy: true });
    try {
      await api(url, "PUT", { notificationEnabled: form.has("enabled"), channelIdOverride: form.get("channel").trim() || null });
      setResult({ message: "Alarmen er gemt." });
    } catch (e) { setResult({ error: e.message }); }
  }
  return <details className="ud-key">
    <summary>Discord for dette tjek</summary>
    {loading && <p>Henter alarm…</p>}
    {error && <p role="alert" className="ud-error">{error}</p>}
    {data && <form className="ud-actions" onSubmit={save}>
      <label className="ud-check"><input type="checkbox" name="enabled" defaultChecked={data.notificationEnabled}/>Send alarm til Discord</label>
      <label className="ud-field">Kanal-id<input name="channel" placeholder="Brug standardkanal" defaultValue={data.channelIdOverride || ""}/></label>
      <button disabled={result.busy}>Gem alarm</button>
      {result.message && <span role="status">{result.message}</span>}
      {result.error && <p role="alert" className="ud-error">{result.error}</p>}
    </form>}
  </details>;
}

function History({ path, hours }) {
  const { canManage } = useWorkspace();
  const [limit, setLimit] = useState(10);
  const [custom, setCustom] = useState(null);
  const windowHours = custom || hours;
  const { data, error, loading } = useResource("/Measurements/path/" + path.id + "?hours=" + windowHours, true);
  const rows = [...(data || [])].sort((a,b) => Date.parse(b.createdAt) - Date.parse(a.createdAt));
  const detail = ["http","api"].includes(path.checkType);
  const heartbeat = path.checkType === "heartbeat";
  const latest = path.latestMeasurement;
  return <div className="ud-stack">
    <div className="ud-between"><h3>{path.displayLabel || path.path}</h3><State summary={path}/></div>
    {latest?.errorReason && <p className="ud-error">{latest.errorReason}</p>}
    {latest?.observation && <p>Målt værdi <strong>{latest.observation}</strong></p>}
    {latest && !heartbeat && <dl className="ud-summary">
      <div><dt>Senest målt</dt><dd>{date(latest.createdAt)}</dd></div>
      {detail && <>
        <div><dt>HTTP</dt><dd>{latest.statusCode || "—"}</dd></div>
        <div><dt>DNS</dt><dd>{ms(latest.dnsLookupMs)}</dd></div>
        <div><dt>Forbindelse</dt><dd>{ms(latest.connectMs)}</dd></div>
        <div><dt>TLS</dt><dd>{ms(latest.tlsHandshakeMs)}</dd></div>
        <div><dt>Første byte</dt><dd>{ms(latest.timeToFirstByteMs)}</dd></div>
      </>}
      <div><dt>Samlet</dt><dd>{ms(latest.totalTimeMs)}</dd></div>
    </dl>}
    {heartbeat && <dl className="ud-summary">
      <div><dt>Seneste signal</dt><dd>{date(path.lastHeartbeatAt)}</dd></div>
      <div><dt>Næste signal</dt><dd>{date(path.heartbeatDueAt)}</dd></div>
      <div><dt>Frist</dt><dd>{date(path.heartbeatDeadlineAt)}</dd></div>
    </dl>}
    <Numbers stats={path}/>
    <div className="ud-between">
      <h3>Målehistorik</h3>
      <form className="ud-actions" onSubmit={e => { e.preventDefault(); setCustom(Number(new FormData(e.currentTarget).get("hours"))); }}>
        <label className="ud-actions">Seneste timer <input type="number" name="hours" defaultValue={windowHours} min="1" max="744" required/></label>
        <button>Vis</button>
      </form>
    </div>
    {loading && <p role="status">Henter historik…</p>}
    {error && <p role="alert" className="ud-error">{error}</p>}
    {data && !heartbeat && <StackedTimingChart measurements={rows} detailed={detail}/>}
    {data && <>
      <div className="ud-readings">
        {rows.slice(0, limit).map(row => <div key={row.id ?? row.createdAt}>
          <span>{date(row.createdAt)}</span><strong>{detail && row.statusCode ? "HTTP " + row.statusCode : row.succeeded === false ? "Fejl" : row.succeeded === true ? "I drift" : "—"}</strong>
          <span>{heartbeat ? "" : ms(row.totalTimeMs)}</span>
          {(row.errorReason || row.observation) && <small>{row.errorReason || row.observation}</small>}
        </div>)}
        {!rows.length && heartbeat && <p>Ingen signaler i perioden.</p>}
      </div>
      {rows.length > limit && <div><button onClick={() => setLimit(n => n + 20)}>Vis flere målinger</button></div>}
    </>}
    {canManage && <Subscription pathId={path.id}/>}
  </div>;
}

export default function MonitorDetails({ monitor, period, hours, search, onEdit, onChange }) {
  const { canEdit, canManage } = useWorkspace();
  const [transfer, setTransfer] = useState(false);
  const [removing, setRemoving] = useState(false);
  const [deleting, setDeleting] = useState(false);
  const [error, setError] = useState("");
  const [params, setParams] = useSearchParams();
  const navigate = useNavigate();
  const location = useLocation();
  const selected = monitor.paths.find(p => String(p.id) === params.get("path")) ||
    monitor.paths.find(p => p.isUp === false) || monitor.paths[0];
  const back = location.state?.from?.startsWith("/?") || location.state?.from === "/" ? "/" : "/monitors";
  const returnParams = new URLSearchParams(search);
  returnParams.delete("path");

  async function remove() {
    setDeleting(true);
    try {
      await api("/Monitors/" + monitor.id, "DELETE");
      navigate("/monitors", { replace: true });
    } catch (e) {
      setError(e.message);
      setDeleting(false);
    }
  }

  return <div className="ud-stack">
    <Link className="ud-return" to={back + (returnParams.size ? "?" + returnParams : "")}><ArrowLeft/>{back === "/" ? "Driftsoverblik" : "Monitorer"}</Link>
    <div className="ud-between">
      <h1>{monitor.baseUrl}</h1>
      <div className="ud-actions">
        {canManage && <button onClick={() => setTransfer(true)}><ArrowRightLeft/>Flyt eller kopiér</button>}
        {canEdit && <button className="ud-primary" onClick={onEdit}><Pencil/>Redigér</button>}
      </div>
    </div>
    <div className="ud-between">
      <div className="ud-actions">
        <State summary={monitor.rollup}/>
        <small>Interval {formatIntervalSeconds(monitor.intervalTime)}</small>
        <small>{monitor.rollup.totalChecks?.toLocaleString("da-DK")} målinger</small>
      </div>
      {period}
    </div>
    {monitor.sslExpiresAt && <div className={"ud-state " + (monitor.sslWarning ? "ud-maint" : "")}>
      <ShieldCheck/>Certifikatet udløber {date(monitor.sslExpiresAt)}
    </div>}
    <Band hours={hours} summary={monitor.rollup}/>
    <Numbers stats={monitor.rollup}/>
    <section className="ud-panel ud-stack">
      <nav className="ud-paths" aria-label="Vælg tjek">
        {monitor.paths.map(p =>
          <button key={p.id} aria-pressed={p.id === selected.id}
            onClick={() => { const next = new URLSearchParams(params); next.set("path", p.id); setParams(next, { replace:true, state:location.state }); }}>
            {p.checkType?.toUpperCase()} {p.path} <State summary={p}/>
          </button>)}
      </nav>
      {selected && <History key={selected.id} path={selected} hours={hours}/>}
    </section>
    {canManage && <div>
      {removing ? <div className="ud-error">
        <strong>Slet {monitor.baseUrl} og hele målehistorikken?</strong>
        <div className="ud-actions"><button disabled={deleting} onClick={() => setRemoving(false)}>Annullér</button>
          <button className="ud-danger" disabled={deleting} onClick={remove}>Ja, slet monitoren</button></div>
        {error && <p role="alert">{error}</p>}
      </div> : <button className="ud-danger" onClick={() => setRemoving(true)}><Trash2/>Slet monitor</button>}
    </div>}
    {transfer && canManage && <TransferDialog monitor={monitor} onClose={() => setTransfer(false)}
      onDone={() => { setTransfer(false); onChange(); navigate("/workspace"); }}/>}
  </div>;
}
