import { useState } from "react";
import { Link, useLocation, useNavigate } from "react-router-dom";
import { ArrowLeft, ArrowRight, CheckCircle, CircleAlert, Globe, Lock, Send } from "lucide-react";
import { useWorkspace } from "../workspace";
import { channels, clock, deliveryStatus, elapsed, ops, severity, useAction, useFeed } from "./shared";

export function DeliveryList({ entries }) {
  return <div className="op-list">
    {entries.map(d => <div key={d.id} className="op-line">
      <div className="op-inline">
        <strong className="op-grow">{d.channels.map(c => channels[c]).join(" · ")} {d.who && "· " + d.who}</strong>
        <span className={"op-state " + (d.state === "sent" ? "ok" : d.state === "failed" ? "" : "waiting")}>
          {d.channel === "subscribers" && d.state === "sent" ? "I abonnentkø" : deliveryStatus[d.state]}</span>
      </div>
      <small>{clock(d.sentAt || d.dueAt)} {d.attempts > 0 && " · " + d.attempts + " forsøg"} {d.failure && " · " + d.failure}</small>
    </div>)}
    {!entries.length && <small>Ingen beskeder registreret.</small>}
  </div>;
}

export default function IncidentDetail({ id, overview }) {
  const { workspace, user, canEdit, canPublish } = useWorkspace();
  const { state } = useLocation();
  const navigate = useNavigate();
  const feed = useFeed("cases/" + id, 10000);
  const action = useAction();
  const [drafts, setDrafts] = useState({ comment: "", publish: "" });
  const [mode, setMode] = useState("comment");
  const [target, setTarget] = useState("");
  const [merge, setMerge] = useState("");
  const [analysis, setAnalysis] = useState(null);
  const back = state?.source
    ? <button className="op-back" onClick={() => navigate(-1)}><ArrowLeft/>Tilbage</button>
    : <Link to="/incidents"><ArrowLeft/>Alle hændelser</Link>;
  if (!feed.data) return <>{back}<p role="status">{feed.error || "Henter sagen…"}</p></>;
  const { issue, people, deliveries } = feed.data;
  const { ownerId, handoverTo, recoveredAt, closedAt, impacts } = issue;
  const canAct = canEdit && !action.working && !feed.error;
  const analysisDraft = analysis || { message: issue.cause, prevention: issue.prevention };
  const submit = (kind, args = {}, notice) => action.run(() => ops("cases/" + id, "POST", {
    version: issue.version, action: kind, ...args
  }), notice);
  const title = closedAt ? "Afsluttet" : recoveredAt ? "Genoprettet · afventer afslutning" :
    impacts.some(x => x.recoveredAt) ? "Delvist genoprettet" : "Nedbrud";
  const remaining = overview.alerts.filter(row => row.id !== issue.id);
  const timeline = [...issue.entries].sort((a,b) => new Date(a.createdAt) - new Date(b.createdAt));
  const unknown = "Tidligere medlem";
  return <>
    <div className="op-inline">{back}<small>{workspace.name} · Sag #{id}</small></div>
    <header className="op-heading">
      <div><h1>{issue.title}</h1>
        <p>{clock(issue.startedAt)} · {elapsed(issue.startedAt, issue.recoveredAt)} påvirket</p></div>
      <div className="op-inline"><span className={recoveredAt ? "op-state ok" : "op-state"}>
        {recoveredAt ? <CheckCircle/> : <CircleAlert/>}{title}</span>
        <select aria-label="Alvorlighedsgrad" disabled={!canAct || !!closedAt} value={issue.severity}
          onChange={e => submit("severity", { severity: Number(e.target.value) })}>
          {Object.entries(severity).map(([v,name]) => <option value={v} key={v}>P{v} · {name}</option>)}
        </select>
      </div>
    </header>
    {(action.error || feed.error) && <p className="ud-error" role="alert">{action.error || feed.error}</p>}
    {action.notice && <p className="op-note" role="status">{action.notice}</p>}
    <section className="op-box">
      <div className="op-inline">
        <div className="op-grow"><h3>{ownerId ? "Ansvarlig · " + (people[ownerId] || unknown) : "Ingen har taget ansvar"}</h3>
          {handoverTo && <small>Afventer accept fra {people[handoverTo] || unknown}. Ansvaret skifter først ved accept.</small>}
          {recoveredAt && <small>Genoprettet {clock(recoveredAt)} {closedAt && " · Afsluttet " + clock(closedAt)}</small>}
        </div>
        {canEdit && !ownerId && !recoveredAt && <button className="ud-primary" disabled={!canAct} onClick={() => submit("claim")}>Tag ansvar</button>}
        {canEdit && handoverTo === user.id && <button className="ud-primary" disabled={!canAct} onClick={() => submit("accept")}>Overtag ansvar</button>}
        {handoverTo && [ownerId, handoverTo].includes(user.id) && <button disabled={!canAct} onClick={() => submit("decline")}>
          {ownerId === user.id ? "Annullér overdragelse" : "Afvis"}</button>}
        {ownerId === user.id && !handoverTo && !recoveredAt && <>
          <select aria-label="Ny ansvarlig" value={target} onChange={e => setTarget(e.target.value)}>
            <option value="">Vælg kollega</option>
            {Object.entries(people).filter(([uid]) => Number(uid) !== user.id).map(([v,name]) =>
              <option value={v} key={v}>{name}</option>)}
          </select>
          <button disabled={!target || !canAct} onClick={() => submit("handover", { targetId: Number(target) })}>Anmod om overtagelse</button>
        </>}
        {canEdit && recoveredAt && !closedAt && <button disabled={!canAct} className="ud-primary" onClick={() => submit("close")}>Afslut sagen</button>}
      </div>
    </section>
    <div className="op-columns">
      <div className="ops">
        <section className="op-box">
          <h2>Tidslinje</h2>
          <ol className="op-timeline">
            {timeline.map(e => <li key={e.id} className={e.isPublic ? "op-public" : ""}>
              <small>{clock(e.createdAt)} · {e.actorId ? people[e.actorId] || unknown : "Automatik"}
                {e.isPublic && " · Offentlig besked"}</small>
              <p>{e.message}</p>
            </li>)}
          </ol>
          {(canEdit || drafts.comment || drafts.publish) && <form className="op-form" onSubmit={async e => {
            e.preventDefault();
            const value = drafts[mode];
            if (await submit(mode, { message: value }, mode === "publish" ? "Opdateringen er offentliggjort." : "Kommentaren er gemt."))
              setDrafts(old => old[mode] === value ? { ...old, [mode]: "" } : old);
          }}>
            <div className="op-inline">
              <button type="button" aria-pressed={mode === "comment"} onClick={() => setMode("comment")}><Lock/>Internt</button>
              {!closedAt && (canPublish || drafts.publish) &&
                <button type="button" aria-pressed={mode === "publish"} onClick={() => setMode("publish")}><Globe/>Offentlig besked</button>}
            </div>
            <label>{mode === "publish" ? "Vises på statussider og sendes til berørte abonnenter" : "Kun synlig for teamet"}
              <textarea rows="4" maxLength="6000" value={drafts[mode]} placeholder={mode === "publish" ? "Hvad skal brugerne vide?" : "Hvad har du undersøgt?"}
                onChange={e => setDrafts({ ...drafts, [mode]: e.target.value })}/></label>
            {mode === "publish" && (!canPublish || closedAt) && <p role="alert">Du kan ikke længere udgive beskeden. Din kladde er bevaret.</p>}
            <button className="ud-primary" disabled={!canAct || !drafts[mode].trim() || (mode === "publish" && (!canPublish || !!closedAt))}>
              <Send/>{mode === "publish" ? "Offentliggør og send" : "Tilføj kommentar"}</button>
          </form>}
        </section>
        <section className="op-box">
          <h2>Årsag og opfølgning</h2>
          <label>Hvad udløste fejlen?
            <textarea rows="3" maxLength="6000" value={analysisDraft.message} readOnly={!canEdit}
              onChange={e => setAnalysis({ ...analysisDraft, message: e.target.value })}/></label>
          <label>Hvordan forebygger vi gentagelser?
            <textarea rows="3" maxLength="6000" value={analysisDraft.prevention} readOnly={!canEdit}
              onChange={e => setAnalysis({ ...analysisDraft, prevention: e.target.value })}/></label>
          {canEdit && <button disabled={!analysis || !canAct} onClick={async () => {
            if (await submit("analysis", analysisDraft, "Årsagsanalysen er gemt.")) setAnalysis(null);
          }}>Gem analyse</button>}
        </section>
      </div>
      <aside className="ops">
        <section className="op-box">
          <h2>Berørte tjek</h2>
          {impacts.map(p => <div key={p.id} className="op-line">
            <Link to={"/monitors/" + p.monitorId}>{p.label} <ArrowRight/></Link>
            <p>{p.recoveredAt ? "I drift igen" : "Nede"} · {elapsed(p.startedAt,p.recoveredAt)}</p>
            <small>{clock(p.startedAt)} – {p.recoveredAt ? clock(p.recoveredAt) : "nu"}</small>
            {!recoveredAt && canEdit && new Set(impacts.map(x => x.pathId)).size > 1 &&
              <button disabled={!canAct} onClick={() => submit("split", { targetId: p.pathId }, "Stien har fået en selvstændig sag.")}>Skil ud</button>}
          </div>)}
          {!recoveredAt && canEdit && !!remaining.length && <div className="op-form">
            <label>Saml med en anden aktiv sag
              <select value={merge} onChange={e => setMerge(e.target.value)}>
                <option value="">Vælg sag</option>
                {remaining.map(item => <option value={item.id} key={item.id}>#{item.id} · {item.title}</option>)}
              </select>
            </label>
            <button disabled={!canAct || !merge} onClick={() => submit("merge", { targetId: Number(merge) })}>Saml tidslinjer</button>
          </div>}
        </section>
        <section className="op-box"><h2>Alarmer og beskeder</h2>
          <small>En leveret besked ændrer ikke, hvem der har ansvaret.</small>
          <DeliveryList entries={deliveries}/>
        </section>
      </aside>
    </div>
  </>;
}
