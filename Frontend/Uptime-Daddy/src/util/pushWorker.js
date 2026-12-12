const path = "/uptime-push.js";
const script = path + "?v=" + import.meta.env.UPTIME_PUSH_VERSION;

export function registerPushWorker() {
  return navigator.serviceWorker.register(script, { updateViaCache:"none" });
}

// Keep the same scope and subscription. Never enrol a new device on login.
export async function refreshExistingPushWorker() {
  if (!("serviceWorker" in navigator)) return;
  const registration = await navigator.serviceWorker.getRegistration("/");
  const active = registration?.active;
  if (!active || registration.installing || registration.waiting) return;
  const current = new URL(active.scriptURL);
  if (current.pathname === path && current.pathname + current.search !== script) {
    await registerPushWorker();
  }
}
