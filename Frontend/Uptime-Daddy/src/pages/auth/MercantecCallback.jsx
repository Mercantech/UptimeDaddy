import Daddy from "../../Daddy";
import { useEffect, useRef, useState } from "react";
import { useNavigate } from "react-router-dom";
import { completeMercantecLogin } from "../../util/mercantec";
import { api } from "../../util/api";
import { clearPreviousLogin, getAccessToken, hasAuthToken, LINK, localReturn, RETURN } from "../../util/auth";

// Kun visningsnavn. API'et validerer identiteten og rettighederne.
function displayIdentity() {
  try {
    const body = getAccessToken().split(".")[1].replace(/-/g, "+").replace(/_/g, "/");
    const bytes = Uint8Array.from(atob(body), c => c.charCodeAt(0));
    const claims = JSON.parse(new TextDecoder().decode(bytes));
    return claims.email || claims.name || "din aktuelle Mercantec-konto";
  } catch { return "din aktuelle Mercantec-konto"; }
}

export default function MercantecCallback() {
  const navigate = useNavigate();
  const [link, setLink] = useState(null);
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const started = useRef(false);

  function finish(manual = false) {
    const path = localReturn(sessionStorage.getItem(RETURN));
    sessionStorage.removeItem(LINK);
    sessionStorage.removeItem(RETURN);
    clearPreviousLogin();
    navigate(manual ? "/settings#konto" : path, { replace: true });
  }
  useEffect(() => {
    if (started.current) return;
    started.current = true;
    const existing = JSON.parse(sessionStorage.getItem(LINK) || "null");
    const resume = existing && hasAuthToken() && !location.search;
    (resume ? Promise.resolve() : completeMercantecLogin())
      .then(() => {
        if (existing) setLink(existing);
        else finish();
      })
      .catch(e => setError(e.message));
    // OAuth-koden er til engangsbrug, også ved StrictMode-genmontering.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  async function confirm() {
    setBusy(true);
    try {
      await api("/migration/confirm", "POST", { ticket: link.ticket });
      finish();
    } catch (e) {
      setError(e.message);
      setBusy(false);
    }
  }

  return <main className="ud-entry">
    <section className="ud-welcome">
      <Daddy variant="coffee"/>
      <span className="ud-brand">UptimeDaddy</span>
      {link ? <>
        <h1>Tilknyt konto</h1>
        <p>Vil du knytte dine monitorer og historik fra <strong>{link.email}</strong> til <strong>{displayIdentity()}</strong>?</p>
        <button className="ud-primary" disabled={busy} onClick={confirm}>Bekræft tilknytning</button>
        <button disabled={busy} onClick={() => finish(!!error)}>{error ? "Anmod om manuel tilknytning" : "Fortsæt uden tilknytning"}</button>
      </> : error ? <button onClick={() => navigate("/login", { replace: true })}>Tilbage til login</button> : <h1>Logger ind…</h1>}
      {error && <p className="ud-error" role="alert">{error}</p>}
    </section>
  </main>;
}
