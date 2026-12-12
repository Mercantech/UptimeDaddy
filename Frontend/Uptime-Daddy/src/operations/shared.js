import { useState, useCallback, useEffect, useRef } from "react";
import { api } from "../util/api";
import { useWorkspace } from "../workspace";

export const zones = [...new Set(["Europe/Copenhagen", "UTC", Intl.DateTimeFormat().resolvedOptions().timeZone,
  ...(Intl.supportedValuesOf?.("timeZone") || [])])];

export const clock = (at, zone) => at ? new Date(at).toLocaleString("da-DK", {
  day: "2-digit", month: "short", hour: "2-digit", minute: "2-digit", timeZone: zone
}) : "—";

export const elapsed = (start, end) => {
  const ms = (end ? new Date(end) : new Date()) - new Date(start);
  const min = Math.max(0, Math.floor(ms / 60000));
  if (!min) return "< 1 min.";
  return (min >= 60 ? Math.floor(min / 60) + " t. " : "") + min % 60 + " min.";
};

export const ops = (path, method, body, workspaceId, signal) =>
  api(path.startsWith("/") ? path : "/operations/" + path, method, body, { workspaceId, signal });

export function useFeed(path, interval = 15000) {
  const { workspace } = useWorkspace();
  const id = workspace.id;
  const [snapshot, setSnapshot] = useState({});
  const active = useRef(null);
  const refresh = useCallback(async () => {
    if (!path) return;
    active.current?.abort();
    const req = new AbortController();
    active.current = req;
    try {
      const data = await ops(path, "GET", null, id, req.signal);
      if (!req.signal.aborted) setSnapshot({ id, path, data, at: new Date() });
    } catch (e) {
      if (!req.signal.aborted) setSnapshot(old => ({
        id, path, error: e.message, at: old.at,
        data: old.id === id && (old.path === path || path.startsWith("duty") && old.path?.startsWith("duty")) &&
          ![401, 403, 404].includes(e.status) ? old.data : null
      }));
    }
  }, [path, id]);
  useEffect(() => {
    const run = () => { if (!document.hidden) void refresh(); };
    void refresh();
    const timer = interval && setInterval(run, interval);
    document.addEventListener("visibilitychange", run);
    window.addEventListener("uptime:operations", run);
    return () => {
      active.current?.abort();
      clearInterval(timer);
      document.removeEventListener("visibilitychange", run);
      window.removeEventListener("uptime:operations", run);
    };
  }, [refresh, interval]);
  const same = snapshot.id === id && snapshot.path === path;
  const preview = !same && snapshot.id === id && snapshot.path?.startsWith("duty") && path?.startsWith("duty");
  return { ...(same || preview ? snapshot : {}), refresh, preview };
}

export function useOperations() {
  const { data, at, error, refresh } = useFeed("overview", 12000);
  return { inboxCount: 0, alerts: [], handovers: [], inbox: [], transfers: [], cases: [], onCall: null,
    ...data, loading: !data && !error, error, at, refresh };
}

export function useAction() {
  const [error, setError] = useState("");
  const [working, setWorking] = useState(false);
  const [notice, setNotice] = useState("");
  async function run(task, message = "") {
    if (working) return;
    setError(""); setWorking(true); setNotice("");
    try {
      await task();
      setNotice(message);
      window.dispatchEvent(new Event("uptime:operations"));
      return true;
    } catch (e) {
      setError(e.message);
      if (e.status === 409) window.dispatchEvent(new Event("uptime:operations"));
      return false;
    } finally { setWorking(false); }
  }
  return { error, working, notice, run };
}

export const channels = { email: "E-mail", push: "Web Push", discord: "Discord", webhook: "Webhook", subscribers: "Abonnenter" };
export const severity = { 1: "Kritisk", 2: "Alvorlig", 3: "Mindre" };
export const deliveryStatus = {
  pending: "Planlagt", sending: "Sender", sent: "Sendt", failed: "Fejlet", cancelled: "Aflyst", waiting: "Afventer kvittering"
};
export const asLocal = (date, zone) => {
  const parts = new Intl.DateTimeFormat("sv-SE", { timeZone: zone, dateStyle: "short", timeStyle: "short" }).format(date);
  return parts.replace(" ", "T");
};

export function isoInZone(value, zone) {
  const wanted = Date.parse(value + ":00Z");
  let guess = wanted;
  for (let i = 0; i < 3; i++) {
    const local = asLocal(new Date(guess), zone);
    if (local === value) return new Date(guess).toISOString();
    guess += wanted - Date.parse(local + ":00Z");
  }
  throw new Error("Tidspunktet findes ikke i den valgte tidszone. Kontrollér sommertid.");
}
