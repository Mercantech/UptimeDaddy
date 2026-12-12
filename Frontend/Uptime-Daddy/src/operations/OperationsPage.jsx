import Daddy from "../Daddy";
import { useEffect, useState } from "react";
import { Link, useLocation, useOutletContext, useParams, useSearchParams } from "react-router-dom";
import { AlertCircle, ArrowRight, ArrowLeftRight, Check, CheckCircle, UserCheck } from "lucide-react";
import { useWorkspace } from "../workspace";
import { clock, elapsed, ops, severity, useAction, useFeed } from "./shared";
import IncidentDetail from "./IncidentDetail";
import Duty from "./Duty";
import Maintenance from "./Maintenance";
import "./operations.css";

function useListPosition(ready) {
  const { key } = useLocation();
  const { user, workspace } = useWorkspace();
  const storageKey = "uptime.return." + user.id + "." + workspace.id;
  useEffect(() => {
    if (!ready) return;
    const raw = sessionStorage.getItem(storageKey);
    if (!raw) return;
    const [from, y, id] = JSON.parse(raw);
    if (from !== key) return;
    sessionStorage.removeItem(storageKey);
    document.getElementById(id)?.focus({ preventScroll:true });
    window.scrollTo({ top:y, behavior:"instant" });
  }, [ready, key, storageKey]);
  return e => {
    const link = e.target.closest("a[id]");
    if (link) sessionStorage.setItem(storageKey, JSON.stringify([key, window.scrollY, link.id]));
  };
}

function CaseRow({ item, inbox, action, lead }) {
  const { workspace } = useWorkspace();
  const to = "/incidents/" + item.id + "?workspace=" + item.workspaceId;
  const origin = { source: inbox ? "/inbox" : "/", origin: workspace.id };
  const status = item.recoveredAt ? "Genoprettet · afventer afslutning"
    : item.affected.length < item.impactCount ? "Delvist genoprettet" : "Nedbrud";
  const direct = (type) => action.run(() => ops("cases/" + item.id, "POST",
    { action: type, version: item.version }, item.workspaceId), "Du har nu ansvaret for sagen.");
  return <article className={lead ? "op-case op-lead" : "op-case"}>
    {lead && <Daddy variant="king"/>}
    <div className="op-grow">
      <div className="op-inline">
        <span className={item.recoveredAt ? "op-state ok" : "op-state"}>
          {item.recoveredAt ? <CheckCircle/> : <AlertCircle/>}{status}</span>
        <small>{inbox && item.workspace + " · "}P{item.severity} · {severity[item.severity]}</small>
      </div>
      <Link id={"op-title-" + item.id} className="op-title" to={to} state={origin}>
        {item.title}<ArrowRight/></Link>
      <p>{item.affected.join(" · ")}</p>
      <small>#{item.id} · {clock(item.startedAt)} · {elapsed(item.startedAt, item.recoveredAt)}
        {" · "}{item.owner ? item.owner + " er ansvarlig" : "Ingen ansvarlig"}
        {item.handover && " → " + item.handover + " afventer accept"}</small>
      {item.nextAt && <p className="op-hint">Næste alarm {clock(item.nextAt)} · {item.nextNames?.join(", ") || "Ingen modtager"}</p>}
    </div>
    {item.canEdit && item.ready && <button className="ud-primary" disabled={action.working}
      onClick={() => direct("claim")}><UserCheck/>Tag ansvar</button>}
    {item.requested && <button className="ud-primary" disabled={action.working}
      onClick={() => direct("accept")}><Check/>Overtag ansvar</button>}
    {!item.requested && !(item.canEdit && item.ready) &&
      <Link id={"op-open-" + item.id} to={to} state={origin} className="ud-button ud-primary">Åbn sagen<ArrowRight/></Link>}
  </article>;
}

function CaseRows({ items, inbox = false, summary = false }) {
  const action = useAction();
  return <>
    {action.error && <p role="alert" className="ud-error">{action.error}</p>}
    {action.notice && <p role="status" className="op-note">{action.notice}</p>}
    {items.map((item, index) => <CaseRow lead={summary && index === 0} key={item.id} item={item} inbox={inbox} action={action}/>)}
  </>;
}

export function OperationsSummary({ operations }) {
  if (operations.error) return <p className="ud-error" role="alert">Hændelser kunne ikke opdateres.
    {operations.at && " Seneste opdatering " + clock(operations.at)} <button onClick={operations.refresh}>Hent igen</button></p>;
  if (!operations.alerts.length) return null;
  return <section className="ops op-box op-alert" aria-label="Aktive hændelser">
    <CaseRows items={operations.alerts.slice(0, 3)} summary/>
    {operations.alerts.length > 3 && <Link to="/incidents?status=active">Se alle {operations.alerts.length} aktive hændelser</Link>}
  </section>;
}

function InboxPage({ overview }) {
  const { workspaces, selectWorkspace, workspace, user } = useWorkspace();
  const originKey = "uptime.inbox.origin." + user.id;
  const origin = Number(sessionStorage.getItem(originKey));
  const capture = useListPosition(!overview.loading && !overview.error);
  useEffect(() => {
    sessionStorage.removeItem(originKey);
    if (origin && origin !== workspace.id && workspaces.some(w => w.id === origin))
      void selectWorkspace(origin, { temporary: true });
  }, [origin, originKey, workspace.id, workspaces, selectWorkspace]);
  const [params, setParams] = useSearchParams();
  const filter = params.get("filter") || "all";
  const visible = overview.inbox.filter(i => filter === "all" || (filter === "handover" ? i.requested : i.ready));
  return <>
    <header className="op-heading"><div><h1>Min indbakke</h1><p>Alarmer og overdragelser på tværs af arbejdsområder.</p></div>
      <select aria-label="Vis i indbakken" value={filter} onChange={e => setParams({ filter: e.target.value }, { replace: true })}>
        <option value="all">Alle mine sager</option><option value="ready">Uden ansvarlig</option>
        <option value="handover">Overdragelser</option>
      </select>
    </header>
    {overview.loading && <p role="status">Henter indbakke…</p>}
    {overview.error && <p role="alert" className="ud-error">{overview.error}</p>}
    {filter !== "ready" && overview.transfers.map(row => <article className="op-box op-inline" key={row.id}>
      <ArrowLeftRight/><strong>{workspaces.find(w => w.id === row.targetId)?.name}</strong>
      <span className="op-grow">Flytning af {row.count} monitorer afventer dit svar.</span>
      <Link to="/workspace" onClick={() => {
        sessionStorage.setItem(originKey, workspace.id);
        void selectWorkspace(row.targetId, { temporary:true });
      }}>Gennemgå</Link>
    </article>)}
    <section className="op-box" onClickCapture={capture}>
      <CaseRows items={visible} inbox/>
      {!visible.length && !overview.loading && !overview.error && <div className="op-empty">
        <Daddy variant="coffee"/><div>
          {filter === "all" && !overview.transfers.length
            ? <><h2>Indbakken er tom</h2><p>Jeg holder øje. Du kan roligt hente en kop kaffe.</p></>
            : <p>Ingen sager i dette udvalg.</p>}
        </div>
      </div>}
    </section>
  </>;
}

function Archive({ overview }) {
  const [params, setParams] = useSearchParams();
  const status = params.get("status") || "all";
  const q = params.get("q") || "";
  const page = Math.max(1, Number(params.get("page")) || 1);
  const old = status === "legacy";
  const feed = useFeed(old ? "/Incidents?pageSize=25&page=" + page :
    "cases?status=" + status + "&page=" + page + "&q=" + encodeURIComponent(q));
  const { data } = feed;
  const capture = useListPosition(!!data);
  const count = data?.count ?? data?.totalCount ?? 0;
  const change = (patch) => setParams({ status, q, page: "1", ...patch }, { replace: true });
  const { workspace } = useWorkspace();
  const [search, setSearch] = useState(q);
  return <>
    <header className="op-heading"><div><h1>Hændelser</h1><p>{overview.alerts.length} aktive · {overview.cases.length - overview.alerts.length} til opfølgning</p></div>
      <form className="op-inline" onSubmit={e => { e.preventDefault(); change({ q: search }); }}>
        {!old && <input aria-label="Find sag" placeholder="Find en tjeneste" type="search" value={search}
          onChange={e => { setSearch(e.target.value); if (!e.target.value) change({ q: "" }); }}/>}
        <select aria-label="Status" value={status} onChange={e => change({ status: e.target.value })}>
          <option value="all">Alle sager</option><option value="active">Nedbrud</option>
          <option value="open">Åbne sager</option><option value="closed">Afsluttede sager</option>
          <option value="legacy">Alle statusskift</option>
        </select>
        {!old && <button>Søg</button>}
      </form>
    </header>
    {feed.error && <p className="ud-error" role="alert">{feed.error}</p>}
    <section className="op-box op-list" onClickCapture={capture}>
      {!data && !feed.error && <p role="status">Henter historik…</p>}
      {data && !count && <p className="op-empty"><Daddy variant="coffee"/>Ingen hændelser matcher dit valg.</p>}
      {data?.items.map(i => old
        ? <article key={i.id} className="op-inline"><span className={i.isUp ? "op-state ok" : "op-state"}>{i.isUp ? "Genoprettet" : "Nedbrud"}</span>
          <strong className="op-grow">{i.websiteUrl}</strong><span>{i.statusCode || "Ukendt"}</span><small>{clock(i.occurredAt)}
            {i.downtimeDurationMs != null && " · " + Math.round(i.downtimeDurationMs / 1000) + " sek."}</small></article>
        : <Link key={i.id} id={"op-archive-" + i.id} to={"/incidents/" + i.id + "?workspace=" + workspace.id} className="op-list-link"
          state={{ source: "/incidents?" + params, origin: workspace.id }}>
          <div className="op-grow"><b>{i.title}</b><small>#{i.id} · P{i.severity} · {clock(i.startedAt)}
            {" · "}{data.people[i.ownerId] || "Ingen ansvarlig"}</small></div>
          <span className={i.recoveredAt ? "op-state ok" : "op-state"}>{i.closedAt ? "Afsluttet" :
            i.recoveredAt ? "Til opfølgning" : i.affected + " tjek fejler"}</span>
          <span>{elapsed(i.startedAt, i.recoveredAt)}</span><ArrowRight/></Link>)}
    </section>
    {count > 25 && <footer className="op-inline">
      <button disabled={page <= 1} onClick={() => change({ page: page - 1 })}>Forrige</button>
      Side {page} af {Math.ceil(count / 25)}
      <button disabled={page * 25 >= count} onClick={() => change({ page: page + 1 })}>Næste</button>
    </footer>}
  </>;
}

export default function OperationsPage() {
  const { pathname, search, state } = useLocation();
  const { incidentId } = useParams();
  const { workspace, workspaces, selectWorkspace, user } = useWorkspace();
  const overview = useOutletContext();
  const target = Number(new URLSearchParams(search).get("workspace"));
  const canOpen = !target || workspaces.some(w => w.id === target);
  useEffect(() => {
    if (!incidentId || !canOpen) return;
    if (state?.source === "/inbox" && state?.origin) sessionStorage.setItem("uptime.inbox.origin." + user.id, state.origin);
    if (target && target !== workspace.id) void selectWorkspace(target, { temporary: true });
  }, [target, workspace.id, state, incidentId, canOpen, selectWorkspace, user.id]);
  return <div className="ops">
    {incidentId ? !canOpen ? <p role="alert">Du har ikke længere adgang. <Link to="/inbox">Gå til indbakken</Link></p> :
      target && target !== workspace.id ? <p role="status">Åbner arbejdsområde…</p> :
        <IncidentDetail key={incidentId} id={incidentId} overview={overview}/> :
      pathname === "/inbox" ? <InboxPage overview={overview}/> :
      pathname === "/on-call" ? <Duty/> :
      pathname === "/maintenance" ? <Maintenance/> :
      <Archive overview={overview}/>}
  </div>;
}
