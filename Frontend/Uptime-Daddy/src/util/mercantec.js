import { createPkcePair, randomUrlSafeString } from "./pkce";
import { getAccessToken, getRefreshToken, setAuthTokens, logout } from "./auth";

const STATE = "mercantec_oauth_state";
const VERIFIER = "mercantec_oauth_verifier";
const issuer = (import.meta.env.VITE_MERCANTEC_ISSUER ?? "https://auth.mercantec.tech").replace(/\/+$/, "");
const clientId = (import.meta.env.VITE_MERCANTEC_CLIENT_ID ?? "").trim();
export const MERCANTEC_ENABLED = Boolean(clientId);
const redirectUri = () => location.origin + "/auth/mercantec/callback";

export async function startMercantecLogin() {
  if (!clientId) throw new Error("Mercantec-login er ikke konfigureret.");
  const { codeVerifier, codeChallenge } = await createPkcePair();
  const state = randomUrlSafeString(24);
  sessionStorage.setItem(STATE, state);
  sessionStorage.setItem(VERIFIER, codeVerifier);
  const params = new URLSearchParams({
    response_type: "code", client_id: clientId, redirect_uri: redirectUri(), state,
    code_challenge: codeChallenge, code_challenge_method: "S256",
  });
  location.assign(issuer + "/oauth/authorize?" + params);
}

async function tokenRequest(params) {
  const response = await fetch(issuer + "/oauth/token", {
    method: "POST",
    headers: { "Content-Type": "application/x-www-form-urlencoded" },
    body: new URLSearchParams({ client_id: clientId, ...params }),
  });
  if (!response.ok) {
    const error = new Error("Kunne ikke forny adgangen hos Mercantec Auth. Prøv at logge ind igen.");
    error.status = response.status;
    throw error;
  }
  return response.json();
}

export async function completeMercantecLogin() {
  const params = new URLSearchParams(location.search);
  const state = sessionStorage.getItem(STATE);
  const codeVerifier = sessionStorage.getItem(VERIFIER);
  sessionStorage.removeItem(STATE);
  sessionStorage.removeItem(VERIFIER);
  history.replaceState(history.state, "", location.pathname);
  if (!state || !codeVerifier || params.get("state") !== state) {
    throw new Error("Loginforsøget kunne ikke bekræftes. Start forfra.");
  }
  if (!params.get("code") || params.has("error")) throw new Error("Login blev afbrudt hos Mercantec Auth.");
  const tokens = await tokenRequest({
    grant_type: "authorization_code", code: params.get("code"),
    code_verifier: codeVerifier, redirect_uri: redirectUri(),
  });
  setAuthTokens(tokens);
}

let pendingRefresh;
export async function refreshAccessToken(sentToken) {
  // Et andet parallelt kald kan allerede have roteret begge tokens.
  if (getAccessToken() !== sentToken) return getAccessToken();
  if (pendingRefresh) return pendingRefresh;
  const refresh = getRefreshToken();
  if (!refresh) {
    logout(true);
    return null;
  }
  pendingRefresh = tokenRequest({ grant_type: "refresh_token", refresh_token: refresh })
    .then(tokens => {
      if (getRefreshToken() !== refresh) return getAccessToken();
      setAuthTokens(tokens);
      return tokens.access_token;
    })
    .catch(error => {
      if ([400, 401, 403].includes(error.status) && getRefreshToken() === refresh) logout(true);
      throw error;
    })
    .finally(() => { pendingRefresh = undefined; });
  return pendingRefresh;
}
