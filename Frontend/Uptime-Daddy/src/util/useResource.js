import { useCallback, useEffect, useRef, useState } from "react";
import { api } from "./api";

const refreshMs = Math.max(5000, Number(import.meta.env.VITE_DASHBOARD_POLL_MS) || 30000);

// Ved netværksfejl vises sidste svar på samme forespørgsel med tidspunkt og advarsel.
export function useResource(path, poll = false, nullIfNotFound = false, withAuth = true) {
  const [state, set] = useState(null);
  const pending = useRef(null);
  const refresh = useCallback(async () => {
    pending.current?.abort();
    if (!path) return;
    const controller = new AbortController();
    pending.current = controller;
    try {
      const data = await api(path, "GET", null, { signal: controller.signal, nullIfNotFound, withAuth });
      if (!controller.signal.aborted) set({ path, data, updated: new Date(), error: null });
    } catch (e) {
      if (!controller.signal.aborted) set(previous => ({
        ...(previous?.path === path && ![403, 404].includes(e.status) ? previous : {}),
        path, error: e.message,
      }));
    }
  }, [path, nullIfNotFound, withAuth]);

  useEffect(() => {
    void refresh();
    const update = () => { if (!document.hidden) void refresh(); };
    const timer = poll && setInterval(update, refreshMs);
    if (poll) document.addEventListener("visibilitychange", update);
    return () => {
      pending.current?.abort();
      clearInterval(timer);
      document.removeEventListener("visibilitychange", update);
    };
  }, [refresh, poll]);
  return { ...(path && state?.path === path ? state : {}), loading: !!path && path !== state?.path, refresh };
}
