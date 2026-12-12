const ACCESS = "uptime.access";
const REFRESH = "uptime.refresh";
export const LINK = "uptime.migration";
export const RETURN = "uptime.return";
export const getAccessToken = () => sessionStorage.getItem(ACCESS);
export const getRefreshToken = () => sessionStorage.getItem(REFRESH);
export const hasAuthToken = () => !!getAccessToken();

// Eneste læsning af det udgåede lokale login. Dets token må kun bruges til migration/begin.
export const previousLogin = () => localStorage.getItem("accessToken");
export function clearPreviousLogin() {
  localStorage.removeItem("accessToken");
  localStorage.removeItem("refreshToken");
}

let currentUser = null;
export function setCurrentUser(user) { currentUser = user; }
export function getUserId() { return currentUser?.workspaceId; }
export function getAuthPayload() {
  if (!currentUser) return null;
  return { ...currentUser, fullName: currentUser.name, userId: getUserId() };
}

export function setAuthTokens({ access_token, refresh_token }) {
  if (!access_token) throw new Error("Mercantec Auth returnerede ingen adgang.");
  sessionStorage.setItem(ACCESS, access_token);
  if (refresh_token) sessionStorage.setItem(REFRESH, refresh_token);
  else sessionStorage.removeItem(REFRESH);
}

export function clearAuthTokens() {
  for (const key of [ACCESS, REFRESH, LINK, RETURN, "uptime.inbox.origin", "mercantec_oauth_state", "mercantec_oauth_verifier"]) {
    sessionStorage.removeItem(key);
  }
  clearPreviousLogin();
  setCurrentUser(null);
}

export function localReturn(path) {
  // Accepter kun en intern rutesti, også efter browserens normalisering.
  if (!path?.startsWith("/") || path.startsWith("//")) return "/";
  try {
    const target = new URL(path, location.origin);
    if (target.origin !== location.origin || target.pathname.startsWith("//") ||
        /^\/(login|register|auth)(\/|$)/.test(target.pathname)) return "/";
    return target.pathname + target.search + target.hash;
  } catch { return "/"; }
}

export function logout(expired = false) {
  const back = localReturn(location.pathname + location.search + location.hash);
  clearAuthTokens();
  if (expired) sessionStorage.setItem(RETURN, back);
  location.replace(expired ? "/login?expired=1" : "/login");
}
