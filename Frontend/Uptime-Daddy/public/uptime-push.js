/* global clients */
// This worker only handles notifications. It can replace the old icon immediately.
self.addEventListener("install", event => event.waitUntil(self.skipWaiting()));

self.addEventListener("push", event => {
  if (!event.data) return;
  const { message, tag, url } = event.data.json();
  event.waitUntil(self.registration.showNotification("UptimeDaddy", {
    body: message, tag, icon: "/favicon.png",
    data: { path: /^\/incidents\/\d+\?workspace=\d+$/.test(url) ? url : "/inbox" }
  }));
});

self.addEventListener("notificationclick", event => {
  event.notification.close();
  event.waitUntil(clients.openWindow(new URL(event.notification.data.path, self.location.origin).href));
});
