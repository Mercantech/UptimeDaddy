import { getAccessToken, getUserId, logout } from "./auth";
import { refreshAccessToken } from "./mercantec";

export const API_URL = (import.meta.env.VITE_API_URL || "/api").replace(/\/+$/, "");
export const api = (path, method, body, options) => fetchCall({ url: API_URL + path, method, body, ...options });

export async function fetchCall({
  url, method = "GET", body, withAuth = true, nullIfNotFound = false, signal,
  workspaceId = getUserId(), headers = {}, responseType = "json",
}) {
  const request = token => {
    const h = new Headers(headers);
    if (body != null) h.set("Content-Type", "application/json");
    if (withAuth && token) h.set("Authorization", "Bearer " + token);
    if (withAuth && workspaceId != null) h.set("X-Workspace-Id", String(workspaceId));
    return fetch(url, { method, headers: h, body: body == null ? undefined : JSON.stringify(body), signal });
  };
  const sent = getAccessToken();
  let response = await request(sent);
  if (response.status === 401 && withAuth) {
    const token = await refreshAccessToken(sent);
    if (token) response = await request(token);
    if (response.status === 401 && token && getAccessToken() === token) logout(true);
  }
  if (response.status === 204 || (response.status === 404 && nullIfNotFound)) return null;
  if (response.ok && responseType === "blob") return response.blob();
  const text = await response.text();
  let data;
  try { data = JSON.parse(text); } catch { data = null; }
  if (!response.ok) {
    const plain = response.headers.get("content-type")?.startsWith("text/plain") && text.length < 500 && text;
    const fallback = response.status === 403 ? "Du har ikke adgang til handlingen." :
      "Handlingen mislykkedes (HTTP " + response.status + ").";
    const error = new Error(data?.message || data?.detail || data?.title || plain || fallback);
    error.status = response.status;
    error.data = data;
    if (response.status === 403 && withAuth && workspaceId != null) {
      window.dispatchEvent(new Event("uptime:permissions"));
    }
    throw error;
  }
  return data;
}
