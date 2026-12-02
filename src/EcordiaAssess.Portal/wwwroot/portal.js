// Small progressive enhancements. Everything works without JavaScript.

// Confirm before destructive actions: <button data-confirm="Are you sure?">
document.addEventListener('submit', e => {
  const btn = e.submitter;
  const msg = btn?.dataset.confirm ?? e.target.dataset.confirm;
  if (msg && !confirm(msg)) e.preventDefault();
});

// Chart columns: show the value under the chart on hover, tap or keyboard focus.
document.querySelectorAll('[data-chart]').forEach(chart => {
  const out = document.getElementById(chart.dataset.chart);
  chart.querySelectorAll('[data-tip]').forEach(el => {
    const show = () => { out.textContent = el.dataset.tip; };
    el.addEventListener('mouseenter', show);
    el.addEventListener('focus', show);
    el.addEventListener('click', show); // a tap on a phone
  });
  chart.addEventListener('mouseleave', () => { out.textContent = out.dataset.default ?? ''; });
});

// Badge form: show only the fields the chosen kind uses.
const kind = document.getElementById('Input_Kind');
if (kind) {
  const sync = () => document.querySelectorAll('[data-kinds]').forEach(el => {
    el.hidden = !el.dataset.kinds.split(' ').includes(kind.value);
  });
  kind.addEventListener('change', sync);
  sync();
}

// Copy buttons: <button data-copy="#id">
document.querySelectorAll('[data-copy]').forEach(btn => btn.addEventListener('click', async () => {
  const el = document.querySelector(btn.dataset.copy);
  await navigator.clipboard.writeText(el.textContent.trim());
  btn.textContent = 'Copied';
}));

// Work sign-in forms: show only the fields the chosen provider needs (<select data-provider>, <... data-show-for="entra">).
document.querySelectorAll('[data-provider-form]').forEach(form => {
  const select = form.querySelector('[data-provider]');
  const sync = () => form.querySelectorAll('[data-show-for]').forEach(el => {
    el.hidden = !el.dataset.showFor.split(' ').includes(select.value);
  });
  select.addEventListener('change', sync);
  sync();
});

// Print buttons: <button data-print>
document.querySelectorAll('[data-print]').forEach(btn => btn.addEventListener('click', () => window.print()));

// Phones: the main links and the account sit behind a Menu button (CSS shows the button at narrow widths only).
const menuBtn = document.querySelector('.menu-btn');
if (menuBtn) {
  const topbar = menuBtn.closest('.topbar');
  const setOpen = open => { topbar.classList.toggle('menu-open', open); menuBtn.setAttribute('aria-expanded', String(open)); };
  menuBtn.hidden = false;
  menuBtn.addEventListener('click', () => setOpen(!topbar.classList.contains('menu-open')));
  document.addEventListener('keydown', e => { if (e.key === 'Escape' && topbar.classList.contains('menu-open')) { setOpen(false); menuBtn.focus(); } });
}

// Tables on a small screen: a table that doesn't fit its width becomes one card per row, each value labelled with its
// column heading. Roles are set so screen readers still announce it as a table when the CSS turns rows into blocks.
const tables = [...document.querySelectorAll('table.data')].filter(t => t.tHead);
tables.forEach(table => {
  const heads = [];
  [...table.tHead.rows[0].cells].forEach(th => {
    const text = th.querySelector('.sr-only') && th.textContent.trim() === th.querySelector('.sr-only').textContent.trim() ? '' : th.textContent.trim();
    for (let i = 0; i < (th.colSpan || 1); i++) heads.push(text);
  });
  table.setAttribute('role', 'table');
  [table.tHead, ...table.tBodies].forEach(g => g.setAttribute('role', 'rowgroup'));
  [...table.tHead.rows[0].cells].forEach(th => th.setAttribute('role', 'columnheader'));
  [...table.tBodies].forEach(body => [...body.rows].forEach(row => {
    row.setAttribute('role', 'row');
    let col = 0;
    [...row.cells].forEach(cell => {
      cell.setAttribute('role', cell.tagName === 'TH' ? 'rowheader' : 'cell');
      if ((cell.colSpan || 1) === 1 && heads[col]) cell.dataset.label = heads[col];
      else cell.classList.add('no-label');
      col += cell.colSpan || 1;
    });
  }));
});
const fitTables = () => tables.forEach(table => {
  table.classList.remove('stacked');
  const box = table.parentElement;
  if (window.innerWidth <= 760 && box.scrollWidth > box.clientWidth + 1) table.classList.add('stacked');
});
let fitTimer;
window.addEventListener('resize', () => { clearTimeout(fitTimer); fitTimer = setTimeout(fitTables, 100); });
fitTables();

// ---- Messaging (section 11) ----

// Live updates: the unread count in the menu, and new messages in an open conversation, without reloading.
if (document.body.dataset.live === 'messages' && 'EventSource' in window) {
  const thread = document.getElementById('thread');
  let busy = false;
  const live = new EventSource('/messages/live');
  live.onmessage = async e => {
    const d = JSON.parse(e.data);
    document.querySelectorAll('[data-unread]').forEach(b => {
      b.firstChild.nodeValue = String(d.unread);
      b.hidden = d.unread === 0;
    });
    if (thread && !busy && d.seq > Number(thread.dataset.seq || 0)) {
      busy = true;
      try {
        const res = await fetch(thread.dataset.itemsUrl, { credentials: 'same-origin' });
        if (res.ok) {
          // Keep any edit or report form someone has open: only swap when none is.
          if (!thread.querySelector('details[open]')) thread.innerHTML = await res.text();
          thread.dataset.seq = String(d.seq);
        }
      } finally { busy = false; }
    }
  };
}

// The send box: the learner-data and off-platform reminders show while typing (the message still sends).
document.querySelectorAll('[data-send-box]').forEach(form => {
  const box = form.querySelector('textarea');
  const files = form.querySelector('input[type=file]');
  const learner = form.querySelector('[data-learner-hint]');
  const offPlatform = form.querySelector('[data-off-platform-hint]');
  const uln = /(^|[^\d+])[1-9]\d{9}(?!\d)/;
  const name = /\b(learner|learners|apprentice|apprentices|candidate|candidates|student|students|trainee)'?s?:?\s+(called\s+|named\s+)?[A-Z][a-z'\-]+/;
  const contact = /[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}|(\+44\s?|\b0)\d(?:[\s\-]?\d){8,10}\b|\b(https?:\/\/|www\.)\S+|\b[a-z0-9\-]+\.(co\.uk|com|org\.uk|org|net|uk|io|me)\b/i;
  const check = () => {
    const t = box.value;
    learner.hidden = !(uln.test(t) || name.test(t) || (files && files.files.length > 0));
    offPlatform.hidden = form.dataset.checkOffPlatform !== 'true' || !contact.test(t);
  };
  box.addEventListener('input', check);
  files?.addEventListener('change', check);
  check();
});

// Browser push on the Alerts page: turn on (asks the browser's permission), or off for this browser.
const pushBox = document.querySelector('[data-push]');
if (pushBox) {
  const status = pushBox.querySelector('[data-push-status]');
  const on = pushBox.querySelector('[data-push-on]');
  const off = pushBox.querySelector('[data-push-off]');
  const token = document.querySelector('input[name="__RequestVerificationToken"]')?.value ?? '';
  const post = (url, body) => fetch(url, { method: 'POST', credentials: 'same-origin', headers: { 'Content-Type': 'application/json', RequestVerificationToken: token }, body: JSON.stringify(body) });
  const key = pushBox.dataset.key;
  const toBytes = s => { const p = (s + '='.repeat((4 - s.length % 4) % 4)).replace(/-/g, '+').replace(/_/g, '/'); return Uint8Array.from(atob(p), c => c.charCodeAt(0)); };
  if (!('serviceWorker' in navigator) || !('PushManager' in window) || !key) {
    status.textContent = 'This browser can\'t show push alerts.';
  } else {
    on.hidden = false;
    navigator.serviceWorker.register('/sw.js').then(async reg => {
      const sub = await reg.pushManager.getSubscription();
      if (sub) { status.textContent = 'Push alerts are on in this browser.'; off.hidden = false; on.hidden = true; }
      on.addEventListener('click', async () => {
        try {
          const s = await reg.pushManager.subscribe({ userVisibleOnly: true, applicationServerKey: toBytes(key) });
          const res = await post('/push/subscribe', s.toJSON());
          status.textContent = res.ok ? 'Push alerts are on in this browser.' : 'Push alerts couldn\'t be turned on.';
          if (res.ok) { on.hidden = true; off.hidden = false; }
        } catch { status.textContent = 'Push alerts weren\'t allowed. You can allow notifications for this site in your browser\'s settings.'; }
      });
      off.addEventListener('click', async () => {
        const s = await reg.pushManager.getSubscription();
        await post('/push/unsubscribe', { endpoint: s?.endpoint ?? null });
        await s?.unsubscribe();
        status.textContent = 'Push alerts are off in this browser.';
        off.hidden = true; on.hidden = false;
      });
    });
  }
}
