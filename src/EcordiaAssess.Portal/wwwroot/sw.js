// Ecordia Assess browser push (messaging, section 11.5): shows the alert and opens the conversation when clicked.
self.addEventListener('push', e => {
  let d = {};
  try { d = e.data ? e.data.json() : {}; } catch { d = { title: 'Ecordia Assess', body: e.data?.text() ?? '' }; }
  e.waitUntil(self.registration.showNotification(d.title || 'Ecordia Assess', { body: d.body || '', icon: '/icon.svg', data: { url: d.url || '/' } }));
});
self.addEventListener('notificationclick', e => {
  e.notification.close();
  const url = e.notification.data?.url || '/';
  e.waitUntil(clients.matchAll({ type: 'window', includeUncontrolled: true }).then(list => {
    for (const c of list) if (c.url === url && 'focus' in c) return c.focus();
    return clients.openWindow(url);
  }));
});
