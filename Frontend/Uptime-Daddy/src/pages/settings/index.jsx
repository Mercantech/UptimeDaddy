import { useState } from "react";
import { Link } from "react-router-dom";
import { useWorkspace } from "../../workspace";
import { api } from "../../util/api";
import { useResource } from "../../util/useResource";
import { logout } from "../../util/auth";
import Daddy from "../../Daddy";

function Feedback({ state }) {
  if (state.error) return <p role="alert" className="ud-error">{state.error}</p>;
  if (state.success) return <p role="status" className="ud-success">{state.success}</p>;
  return null;
}

function Account() {
  const { user, reload } = useWorkspace();
  const [state, set] = useState({});
  const pending = user.pendingMigration;
  const approved = user.migrationStatus === "approved";
  async function request(e) {
    e.preventDefault();
    set({ busy:true });
    try {
      await api("/migration/request", "POST", { email:new FormData(e.currentTarget).get("email").trim() });
      await reload();
      set({});
    } catch (e) { set({ error:e.message }); }
  }
  return <section className="ud-panel ud-stack" id="konto">
    <div className="ud-between"><div><h2>{user.name}</h2><small>{user.email}</small></div>
      <button onClick={() => logout()}>Log ud af UptimeDaddy</button>
    </div>
    <h3>Tidligere UptimeDaddy-konto</h3>
    {pending && <p className="ud-note">Din anmodning afventer godkendelse.</p>}
    {approved && <p className="ud-success">Din tidligere konto er tilknyttet.</p>}
    {user.migrationStatus === "rejected" && <p className="ud-error">Din anmodning blev afvist. Kontrollér adressen, før du prøver igen.</p>}
    {!pending && !approved && <>
      <div className="ud-mascot-note"><Daddy variant="coffee"/>
        <p className="ud-meta">Savner du dine gamle monitorer? Skriv den e-mailadresse, du brugte hos UptimeDaddy. En administrator skal bekræfte, at kontoen er din.</p>
      </div>
      <form className="ud-fields" onSubmit={request}>
        <label className="ud-field">Tidligere e-mailadresse<input name="email" type="email" maxLength={254} required/></label>
        <button disabled={state.busy}>Anmod om tilknytning</button>
      </form>
    </>}
    <Feedback state={state}/>
  </section>;
}

function Review() {
  const { data, loading, error, refresh } = useResource("/migration/requests", true);
  const [state, set] = useState({});
  async function decide(row, approve) {
    if (!window.confirm(approve ? "Bekræfter du, at " + row.email + " ejer den gamle konto " + row.requestedEmail + "?" :
      "Afvis anmodningen fra " + row.email + "?")) return;
    set({ busy:true });
    try {
      await api("/migration/requests/" + row.id, "POST", { approve });
      await refresh();
      set({ success:approve ? "Kontoen er tilknyttet." : "Anmodningen er afvist." });
    } catch (e) { set({ error:e.message }); }
  }
  return <section className="ud-panel ud-stack">
    <h2>Konti til godkendelse</h2>
    <p className="ud-meta">Bekræft ejerskab uafhængigt af e-mailadressen, inden du godkender.</p>
    {loading && <p>Henter anmodninger…</p>}
    {error && <p role="alert" className="ud-error">{error}</p>}
    {data?.length === 0 && <p>Ingen ventende anmodninger.</p>}
    {data?.map(row => <div className="ud-row" key={row.id}>
      <div>
        <strong>{row.name} ({row.email})</strong>
        <p>Ønsker tilknytning til {row.requestedEmail}</p>
        <small>{new Date(row.createdAt).toLocaleString("da-DK")}</small>
      </div>
      <div className="ud-actions">
        <button disabled={state.busy} className="ud-primary" onClick={() => decide(row,true)}>Godkend</button>
        <button disabled={state.busy} className="ud-danger" onClick={() => decide(row,false)}>Afvis</button>
      </div>
    </div>)}
    <Feedback state={state}/>
  </section>;
}

function Notifications({ discord = false }) {
  const path = discord ? "/discord/integration" : "/email/notifications";
  const { data, loading, error, refresh } = useResource(path, false, discord);
  const [state, set] = useState({});
  async function save(e) {
    e.preventDefault();
    const form = new FormData(e.currentTarget);
    set({ busy:true });
    try {
      const body = { enabled:form.has("enabled") };
      if (discord) Object.assign(body, {guildId:form.get("guildId").trim(), defaultChannelId:form.get("channel").trim()});
      await api(path, "PUT", body);
      await refresh();
      set({ success:"Indstillingerne er gemt." });
    } catch (e) { set({ error:e.message }); }
  }
  async function test() {
    set({ busy:true });
    try {
      const result = await (discord ? api("/discord/reports/trigger", "POST", { reportType:"summary" }) : api(path + "/test", "POST"));
      set({ success:discord ? "Rapporten er bestilt til den gemte standardkanal." : result?.message || "Testmailen er sendt." });
    } catch (e) { set({ error:e.message }); }
  }
  return <section className="ud-panel ud-stack">
    <h2>{discord ? "Discord" : "E-mail"}</h2>
    {loading ? <p>Henter indstillinger…</p> : error ? <p className="ud-error" role="alert">{error}</p> :
      <form className="ud-stack" onSubmit={save}>
        {discord ? <>
          <p className="ud-meta">Vælg server og standardkanal til rapporter og alarmer. Du kan vælge en anden kanal for hvert tjek under Monitorer.</p>
          <div className="ud-fields">
            <label className="ud-field">Server-id<input name="guildId" defaultValue={data?.guildId || ""} required inputMode="numeric"/></label>
            <label className="ud-field">Standardkanal-id<input name="channel" defaultValue={data?.defaultChannelId || ""} required inputMode="numeric"/></label>
          </div>
        </> : !data?.configured && <p className="ud-note">SMTP er ikke konfigureret på serveren. E-mails afsendes først, når den er klar.</p>}
        <label className="ud-check"><input name="enabled" type="checkbox" defaultChecked={data?.enabled !== false}/>
          {discord ? "Aktivér integrationen" : "Send e-mail ved nedbrud og genoprettelse"}
        </label>
        <div className="ud-actions">
          <button className="ud-primary" disabled={state.busy}>Gem {discord ? "Discord" : "e-mail"}</button>
          <button type="button" disabled={state.busy || !(discord ? data?.enabled : data?.configured)} onClick={test}>
            {discord ? "Send testrapport" : "Send testmail"}
          </button>
        </div>
      </form>}
    <Feedback state={state}/>
  </section>;
}

export default function Settings() {
  const { user, canManage, workspace } = useWorkspace();
  return <>
    <div className="ud-titleline"><h1>Indstillinger</h1><Link to="/workspace">Administrér arbejdsområde</Link></div>
    <div className="ud-stack">
      <Account/>
      {user.canReview && <Review/>}
      <div className="ud-between">
        <h2>Alarmer i {workspace.name}</h2><Link to="/on-call">Vagtplan og øvrige kanaler</Link>
      </div>
      {canManage ? <><Notifications/><Notifications discord/></> : <p className="ud-note">En administrator kan opdatere dit teams alarmer.</p>}
    </div>
  </>;
}
