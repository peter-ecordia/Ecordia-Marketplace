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
