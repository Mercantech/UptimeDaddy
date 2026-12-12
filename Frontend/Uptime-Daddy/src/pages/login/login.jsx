import { useState } from "react";
import { LogIn, Link2 } from "lucide-react";
import { api } from "../../util/api";
import { clearPreviousLogin, LINK, previousLogin } from "../../util/auth";
import { MERCANTEC_ENABLED, startMercantecLogin } from "../../util/mercantec";
import logo from "../../assets/logo.png";

export default function Login() {
  const [legacy, setLegacy] = useState(() => !!previousLogin());
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  async function login(link) {
    setBusy(true);
    setError("");
    try {
      sessionStorage.removeItem(LINK);
      if (link) {
        const result = await api("/migration/begin", "POST", null, {
          withAuth: false, headers: { Authorization: "Bearer " + previousLogin() },
        });
        if (!result?.ticket) throw new Error("Koblingen kunne ikke startes.");
        sessionStorage.setItem(LINK, JSON.stringify(result));
        clearPreviousLogin();
      }
      await startMercantecLogin();
    } catch (e) {
      if (link && [400, 401, 403, 409, 410].includes(e.status)) {
        clearPreviousLogin();
        setLegacy(false);
        setError("Den gamle session kan ikke bruges. Log ind med Mercantec og anmod om manuel tilknytning i Indstillinger.");
      } else setError(e.message);
      setBusy(false);
    }
  }

  return <main className="ud-entry">
    <section>
      <div className="ud-between"><span className="ud-brand">UptimeDaddy</span><img src={logo} className="ud-signature" alt=""/></div>
      <h1>Log ind</h1>
      <p>Følg dine tjenester, håndtér hændelser og se, hvem der har vagten.</p>
      {new URLSearchParams(location.search).has("expired") && <p role="status">Din session er udløbet.</p>}
      {legacy && <p>Du har en tidligere UptimeDaddy-session. Tilknyt din konto for at beholde dine monitorer og deres historik.</p>}
      {!MERCANTEC_ENABLED ? <p className="ud-error" role="alert">Mercantec-login er ikke konfigureret. Kontakt administratoren.</p> : <>
        {legacy && <button className="ud-primary" disabled={busy} onClick={() => login(true)}><Link2/>Tilknyt Mercantec-konto</button>}
        <button className={legacy ? "" : "ud-primary"} disabled={busy} onClick={() => login(false)}><LogIn/>Log ind med Mercantec</button>
      </>}
      {error && <p className="ud-error" role="alert">{error}</p>}
      {!legacy && <small>Har du brugt UptimeDaddy før? Du kan tilknytte din gamle konto under Indstillinger efter login.</small>}
    </section>
  </main>;
}
