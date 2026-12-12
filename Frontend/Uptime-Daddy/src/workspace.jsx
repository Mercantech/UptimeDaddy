import { createContext, useCallback, useContext, useEffect, useRef, useState } from "react";
import { api } from "./util/api";
import { setCurrentUser } from "./util/auth";

export const Workspace = createContext(null);
export const useWorkspace = () => useContext(Workspace);

export function useWorkspaceProfile() {
  const [user, setUser] = useState(null);
  const [error, setError] = useState("");
  const [notice, setNotice] = useState("");
  const version = useRef(0);
  const temporaryId = useRef(null);
  const profile = useRef(null);

  const apply = useCallback((data, preferred) => {
    const find = id => data.workspaces.find(w => String(w.id) === String(id));
    const selected = find(preferred) || find(data.workspaceId) || data.workspaces.find(w => w.personal);
    if (!selected) throw new Error("Intet tilgængeligt arbejdsområde.");
    const old = profile.current;
    if (old && !find(old.workspaceId)) {
      setNotice("Du har ikke længere adgang til det forrige arbejdsområde. Du ser nu " + selected.name + ".");
      temporaryId.current = null;
    }
    const next = { ...data, workspaceId: selected.id };
    setCurrentUser(next);
    profile.current = next;
    setUser(next);
    setError("");
  }, []);

  const reload = useCallback(async ({ restoreSelection = false } = {}) => {
    if (restoreSelection) temporaryId.current = null;
    const requestId = ++version.current;
    try {
      const me = await api("/me", "GET", null, { workspaceId: null });
      if (requestId === version.current) apply(me, temporaryId.current);
    } catch (e) {
      if (requestId === version.current) setError(e.message);
    }
  }, [apply]);

  const selectWorkspace = useCallback(async (id, { temporary = false } = {}) => {
    if (!temporary) await api("/workspaces/select", "POST", { workspaceId: id });
    temporaryId.current = temporary ? id : null;
    ++version.current;
    if (profile.current.workspaces.some(w => String(w.id) === String(id))) {
      apply(profile.current, id);
    } else await reload();
  }, [apply, reload]);

  useEffect(() => {
    const refresh = () => { if (!document.hidden) void reload(); };
    const first = setTimeout(reload, 0);
    const timer = setInterval(refresh, 45000);
    window.addEventListener("uptime:permissions", refresh);
    document.addEventListener("visibilitychange", refresh);
    return () => {
      clearTimeout(first);
      clearInterval(timer);
      window.removeEventListener("uptime:permissions", refresh);
      document.removeEventListener("visibilitychange", refresh);
    };
  }, [reload]);

  const workspaces = user?.workspaces ?? [];
  const workspace = workspaces.find(w => w.id === user?.workspaceId);
  const canManage = ["owner", "admin"].includes(workspace?.role);
  const canEdit = canManage || workspace?.role === "operator";
  const canPublish = canManage || (canEdit && !!workspace?.canPublish);
  return { user, workspace, workspaces, canManage, canEdit, canPublish, reload, selectWorkspace, error,
    notice, dismiss: () => setNotice("") };
}
