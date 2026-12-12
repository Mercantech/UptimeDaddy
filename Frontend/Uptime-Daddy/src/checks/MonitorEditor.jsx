import { useEffect, useRef, useState } from "react";
import { CheckCircle2, Copy, Play, Plus, Trash2, TriangleAlert, X } from "lucide-react";
import { api, API_URL } from "../util/api";
import { useWorkspace } from "../workspace";
import "./editor.css";

const TYPES = { http: "Web og HTTP", api: "API og JSON", dns: "DNS", tcp: "TCP-port", tls: "TLS-certifikat", heartbeat: "Heartbeat" };
const DEFAULTS = {
  scheme: "https", method: "GET", followRedirects: true, statusCodes: "200-299",
  jsonField: "", jsonExpected: "", dnsExpected: "", port: null, maxTimeMs: null, graceSeconds: 300, warnDays: 14,
};
const number = value => value === "" ? null : Number(value);
const time = value => value ? new Date(value).toLocaleString("da-DK") : "Afventer signal";
const fresh = (p = {}) => ({
  path: "/", displayLabel: "", keyword: "", keywordMustContain: true, checkType: "http", ...p,
  options: { ...DEFAULTS, ...p.options },
});
function payload(p) {
  const { id, path, checkType, displayLabel, configVersion, keyword, keywordMustContain, options: o } = p;
  const web = ["http", "api"].includes(checkType);
  const options = {};
  if (web) Object.assign(options, {
    scheme: o.scheme, method: o.method, followRedirects: o.followRedirects, statusCodes: o.statusCodes,
  });
  if (checkType === "api") Object.assign(options, { jsonField: o.jsonField, jsonExpected: o.jsonExpected });
  if (checkType === "dns") options.dnsExpected = o.dnsExpected;
  if (checkType === "heartbeat") options.graceSeconds = o.graceSeconds;
  else options.maxTimeMs = o.maxTimeMs;
  if (["tcp", "tls"].includes(checkType)) options.port = o.port;
  if (checkType === "tls" || (web && o.scheme === "https")) options.warnDays = o.warnDays;
  return { id, path, displayLabel: displayLabel || null, configVersion, checkType, options,
    keyword: web ? keyword || null : null, keywordMustContain };
}

function Result({ result }) {
  if (!result) return null;
  if (result.heartbeatDueAt) return <div className="ud-note" role="status">
    <strong>Hvis jobbet melder sig nu</strong>
    <div>Næste signal {time(result.heartbeatDueAt)} · Frist {time(result.heartbeatDeadlineAt)}</div>
  </div>;
  const Icon = result.succeeded ? CheckCircle2 : TriangleAlert;
  return <div className={"ck-result " + (result.succeeded ? "ud-success" : "ud-error")} role="status">
    <Icon aria-hidden="true" />
    <div><strong>{result.succeeded ? "Tjekket lykkedes" : result.errorReason || "Tjekket mislykkedes"}</strong>
      <p>{[result.observation, result.statusCode > 0 && result.observation !== "HTTP " + result.statusCode &&
        "HTTP " + result.statusCode, result.totalTimeMs != null && Math.round(result.totalTimeMs) + " ms",
        result.sslExpiresAt && "Udløber " + time(result.sslExpiresAt)].filter(Boolean).join(" · ")}</p>
    </div>
  </div>;
}

function HeartbeatKey({ entry }) {
  const [notice, setNotice] = useState("");
  const endpoint = new URL(API_URL + "/heartbeat", window.location.origin).href;
  const command = "curl -X POST -H 'X-Heartbeat-Key: " + entry.key + "' '" + endpoint + "'";
  const copy = async () => {
    try { await navigator.clipboard.writeText(command); setNotice("Kommandoen er kopieret."); }
    catch { setNotice("Markér kommandoen og kopiér den manuelt."); }
  };
  const signal = async () => {
    try {
      await api("/heartbeat", "POST", null, { withAuth: false, headers: { "X-Heartbeat-Key": entry.key } });
      setNotice("Signalet er gemt. Næste frist regnes fra nu.");
    } catch (e) { setNotice(e.message); }
  };
  return <section className="ud-panel ud-stack">
    <h3>{entry.label}</h3>
    <code className="ck-secret">{command}</code>
    <div className="ud-actions"><button type="button" onClick={copy}><Copy />Kopiér</button>
      <button type="button" onClick={signal}><Play />Send signal nu</button>
    </div>
    {notice && <small role="status">{notice}</small>}
  </section>;
}

export default function MonitorEditor({ monitor, onSaved, onClose }) {
  const { workspace, canEdit, canManage } = useWorkspace();
  const dialog = useRef(null);
  const [paths, setPaths] = useState(() => monitor?.paths?.length ? monitor.paths.map(fresh) : [fresh()]);
  const [baseUrl, setUrl] = useState(monitor?.baseUrl || "");
  const [intervalTime, setIntervalTime] = useState(monitor?.intervalTime ?? 60);
  const [active, setActive] = useState(0);
  const [deleted, setDeleted] = useState([]);
  const [dirty, setDirty] = useState(false);
  const [pending, setPending] = useState("");
  const [error, setError] = useState("");
  const [result, setResult] = useState(null);
  const [completed, setCompleted] = useState(null);
  const [workspaceId] = useState(workspace.id);
  const path = paths[active];
  const type = path.checkType;
  const o = path.options;
  const web = type === "http" || type === "api";
  const jobs = paths.every(p => p.checkType === "heartbeat");
  const valid = canEdit && workspaceId === workspace.id;
  const busy = Boolean(pending);
  useEffect(() => {
    const node = dialog.current;
    node.showModal();
    return () => node.close();
  }, []);

  function close() {
    if (busy) return;
    if (completed) { onSaved(completed.saved); return; }
    if (!dirty || window.confirm("Vil du kassere dine ændringer?")) onClose();
  }
  function change() { setDirty(true); setError(""); setResult(null); }
  function patch(changes) {
    change();
    setPaths(rows => rows.map((row, i) => i === active ? { ...row, ...changes } : row));
  }
  const option = changes => patch({ options: { ...o, ...changes } });
  function add() {
    change();
    setPaths([...paths, fresh()]);
    setActive(paths.length);
  }
  function remove() {
    if (path.id && !window.confirm("Ved gem fjernes dette tjek og dets målinger permanent. Fortsæt?")) return;
    if (path.id) setDeleted([...deleted, path.id]);
    change();
    setPaths(paths.filter((_, i) => i !== active));
    setActive(Math.max(0, active - 1));
  }

  async function test() {
    if (!baseUrl.trim()) { setError("Angiv et domæne eller jobnavn."); return; }
    setPending("test"); setError(""); setResult(null);
    try {
      setResult(await api("/Monitors/ping", "POST", { url: baseUrl, intervalTime, ...payload(path) }, { workspaceId }));
    } catch (e) { setError(e.message); }
    finally { setPending(""); }
  }

  async function save(e) {
    e.preventDefault();
    if (busy || !valid) return;
    setPending("save"); setError("");
    try {
      const data = { baseUrl, intervalTime, paths: paths.map(payload), deletedPathIds: deleted };
      const saved = await api(monitor ? "/Monitors/" + monitor.id : "/Monitors", monitor ? "PUT" : "POST", data, { workspaceId });
      const newKeys = saved.paths.filter(p => p.checkType === "heartbeat" &&
        (!p.hasHeartbeatKey || paths.some(item => item.id === p.id && item.rotate)));
      if (!newKeys.length) { onSaved(saved); return; }
      const keys = [];
      for (const p of newKeys) {
        try {
          const issued = await api("/Monitors/paths/" + p.id + "/heartbeat-key", "POST", null, { workspaceId });
          keys.push({ ...issued, id: p.id, label: p.displayLabel || saved.baseUrl });
        } catch { setError("Monitoren er gemt. En nøgle kunne ikke oprettes. Åbn tjekket igen for at få en ny nøgle."); }
      }
      setCompleted({ saved, keys });
    } catch (failure) { setError(failure.message); }
    finally { setPending(""); }
  }

  return <dialog ref={dialog} className="ck-editor" aria-labelledby="ck-heading"
    onCancel={e => { e.preventDefault(); close(); }}>
    <header className="ud-between">
      <div className="ud-mascot-note">
        <Daddy variant="peek"/>
        <div><small>{workspace.name}</small>
          <h2 id="ck-heading">{completed ? "Heartbeat er gemt" : monitor ? "Redigér monitor" : "Ny monitor"}</h2>
        </div>
      </div>
      <button type="button" className="ud-plain" disabled={busy} onClick={close} aria-label="Luk"><X /></button>
    </header>
    {completed ? <div className="ud-stack ck-content">
      {completed.keys.length > 0 && <p>Kopiér kommandoen til dit job, og kør den efter en vellykket afslutning. Nøglen vises kun denne ene gang.</p>}
      {completed.keys.map(k => <HeartbeatKey key={k.id} entry={k} />)}
      {error && <div className="ud-error" role="alert">{error}</div>}
      <button type="button" className="ud-primary" onClick={close}>Færdig</button>
    </div> : <form onSubmit={save}>
      <fieldset disabled={busy || !valid} className="ck-content ud-stack">
        <div className="ck-main">
          <label className="ud-field">{jobs ? "Jobnavn" : "Domæne eller adresse"}
            <input autoComplete="off" required value={baseUrl} maxLength={2048} placeholder={jobs ? "Natlig backup" : "eksempel.dk"}
              onChange={e => { change(); setUrl(e.target.value); }} />
          </label>
          <label className="ud-field">Interval i sekunder
            <input required type="number" min="5" max="2678400" value={intervalTime ?? ""} onChange={e => { change(); setIntervalTime(number(e.target.value)); }} />
          </label>
        </div>
        <div className="ck-list" role="group" aria-label="Tjek på monitoren">
          {paths.map((row, i) => <button type="button" key={row.id ?? "new-" + i} aria-pressed={i === active}
            onClick={() => { setActive(i); setResult(null); setError(""); }}>
            {row.displayLabel || TYPES[row.checkType] + " " + (i + 1)}
          </button>)}
          <button type="button" className="ud-plain" onClick={add} disabled={paths.length >= 64}><Plus />Tilføj tjek</button>
        </div>
        <div className="ud-fields">
          <label className="ud-field">Type af tjek
            <select value={type} onChange={e => {
              const next = e.target.value;
              patch({ checkType: next, options: { ...o, method: next === "api" && o.method === "HEAD" ? "GET" : o.method,
                port: next === "tcp" || next === "tls" ? o.port || 443 : null } });
            }}>{Object.entries(TYPES).map(([v, label]) => <option key={v} value={v}>{label}</option>)}</select>
          </label>
          <label className="ud-field">Navn på tjek
            <input value={path.displayLabel || ""} maxLength={120} placeholder="Valgfrit navn" onChange={e => patch({ displayLabel: e.target.value })} />
          </label>
        </div>
        {web && <>
          <div className="ck-web">
            <label className="ud-field">Protokol<select value={o.scheme} onChange={e => option({ scheme: e.target.value })}>
              <option value="https">HTTPS</option><option value="http">HTTP</option></select></label>
            <label className="ud-field">Metode<select value={o.method} onChange={e => option({ method: e.target.value })}>
              {["GET", "HEAD", "OPTIONS", "POST"].filter(m => type !== "api" || m !== "HEAD").map(m => <option key={m}>{m}</option>)}
            </select></label>
            <label className="ud-field">Sti<input value={path.path} onChange={e => patch({ path: e.target.value })} placeholder="/health" /></label>
          </div>
          {o.method === "POST" && <small>POST sendes uden indhold. Brug kun en adresse, der tåler gentagne kald.</small>}
          <div className="ud-fields">
            <label className="ud-field">Godkendte HTTP-koder<input required maxLength={120} value={o.statusCodes} placeholder="200-299,304" onChange={e => option({ statusCodes: e.target.value })} /></label>
            <label className="ud-check"><input type="checkbox" checked={o.followRedirects} onChange={e => option({ followRedirects: e.target.checked })} />Følg omdirigeringer</label>
          </div>
          {o.method !== "HEAD" && <div className="ud-fields">
            <label className="ud-field">Tekstkrav<select value={path.keywordMustContain ? "must" : "mustNot"} onChange={e => patch({ keywordMustContain: e.target.value === "must" })}>
              <option value="must">Skal indeholde</option><option value="mustNot">Må ikke indeholde</option>
            </select></label>
            <label className="ud-field">Tekst i svaret<input maxLength={512} value={path.keyword ?? ""} onChange={e => patch({ keyword: e.target.value })} placeholder="Valgfri tekst" /></label>
          </div>}
          {type === "api" && <div className="ud-fields">
            <label className="ud-field">JSON-felt<input placeholder="checks.0.status" value={o.jsonField ?? ""} maxLength={200} onChange={e => option({ jsonField: e.target.value })} /></label>
            <label className="ud-field">Forventet værdi<input placeholder="healthy" value={o.jsonExpected ?? ""} maxLength={512} onChange={e => option({ jsonExpected: e.target.value })} /></label>
            <small>Uden et felt tjekker vi, om svaret er gyldig JSON. Skriv fx true for en boolesk værdi eller "true" for tekst.</small>
          </div>}
        </>}
        {type === "dns" && <label className="ud-field">Forventet IP-adresse
          <input placeholder="Valgfri IPv4 eller IPv6" value={o.dnsExpected ?? ""} onChange={e => option({ dnsExpected: e.target.value })} /></label>}
        {type === "heartbeat" ? <>
          <label className="ud-field">Tilladt forsinkelse i sekunder
            <input type="number" min="0" max="604800" required value={o.graceSeconds ?? ""} onChange={e => option({ graceSeconds: number(e.target.value) })} /></label>
          {path.hasHeartbeatKey ? <>
            <div className="ck-times">{[["Seneste signal", path.lastHeartbeatAt], ["Næste signal", path.heartbeatDueAt], ["Frist", path.heartbeatDeadlineAt]]
              .map(([label, at]) => <div key={label}><small>{label}</small><div>{time(at)}</div></div>)}</div>
            <label className="ud-check"><input type="checkbox" checked={Boolean(path.rotate)} onChange={e => patch({ rotate: e.target.checked })} />Erstat nøglen ved gem. Den nuværende nøgle holder op med at virke.</label>
          </> : <p className="ud-note">Når du gemmer, får du en privat nøgle til jobbet. Første interval starter, når nøglen udstedes.</p>}
        </> : <div className="ud-fields">
          {["tcp", "tls"].includes(type) && <label className="ud-field">Port
            <input required type="number" min="1" max="65535" value={o.port ?? ""} onChange={e => option({ port: number(e.target.value) })} /></label>}
          <label className="ud-field">Maksimal svartid i ms
            <input type="number" value={o.maxTimeMs ?? ""} placeholder="Valgfri grænse" min="1" max="10000" onChange={e => option({ maxTimeMs: number(e.target.value) })} /></label>
          {(type === "tls" || (web && o.scheme === "https")) && <label className="ud-field">Varsel før certifikatudløb i dage
            <input type="number" min="1" max="365" required value={o.warnDays ?? ""} onChange={e => option({ warnDays: number(e.target.value) })} /></label>}
        </div>}
        <div className="ud-between">
          <button type="button" onClick={test}><Play />{pending === "test" ? "Tester…" : type === "heartbeat" ? "Beregn frist" : "Test tjek"}</button>
          {paths.length > 1 && (!path.id || canManage) && <button type="button" className="ud-danger" onClick={remove}><Trash2 />Fjern tjek</button>}
        </div>
        <Result result={result} />
      </fieldset>
      <footer>
        {(error || !valid) && <div role="alert" className="ud-error">{error || "Du har ikke længere adgang til at gemme i dette arbejdsområde."}</div>}
        <div className="ud-actions">
          <button type="button" disabled={busy} onClick={close}>Annullér</button>
          <button type="submit" className="ud-primary" disabled={busy || !valid}>{pending === "save" ? "Gemmer…" : monitor ? "Gem ændringer" : "Opret monitor"}</button>
        </div>
      </footer>
    </form>}
  </dialog>;
}
import Daddy from "../Daddy";
