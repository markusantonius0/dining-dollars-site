const $ = id => document.getElementById(id);
const money = cents => (cents / 100).toLocaleString('en-US', { style: 'currency', currency: 'USD' });
const day = (date, options = { month: 'short', day: 'numeric' }) =>
  new Date(`${date}T12:00:00Z`).toLocaleDateString('en-US', { ...options, timeZone: 'UTC' }).replace(/ (?=\d+$)/, '\u00a0'); // keeps "Nov 7" on one line
const count = (n, word) => `${n} ${word}${n === 1 ? '' : 's'}`;
let state = null;
let working = false;

// Returns the answer, or null after sending an expired sign-in back to Cloudflare's sign-in page.
async function api(path, method = 'GET', body) {
  const res = await fetch(path, {
    method, redirect: 'manual', cache: 'no-store', body: body && JSON.stringify(body),
    headers: body ? { 'Content-Type': 'application/json' } : {},
  });
  if (res.type === 'opaqueredirect' || res.status === 401 || !(res.headers.get('Content-Type') ?? '').includes('json')) {
    location.reload();
    return null;
  }
  const data = await res.json();
  if (!res.ok) throw new Error(data.error || 'Something went wrong. Try again in a minute.');
  return data;
}

function when(ms) {
  const d = new Date(ms);
  const time = d.toLocaleTimeString('en-US', { hour: 'numeric', minute: '2-digit' });
  const days = Math.round((new Date().setHours(0, 0, 0, 0) - new Date(ms).setHours(0, 0, 0, 0)) / 86_400_000);
  if (days === 0) return `Updated today at ${time}`;
  if (days === 1) return `Updated yesterday at ${time}`;
  return `Updated ${d.toLocaleDateString('en-US', { weekday: 'short', month: 'short', day: 'numeric' })} at ${time}`;
}

function notice(text, kind = 'info') {
  $('notice').hidden = !text;
  $('notice').dataset.kind = kind;
  $('notice').textContent = text ?? '';
}

function renderNotice() {
  const { hasLogin, updating, problem, settings, plan, current } = state;
  if (working || updating) return notice('Signing in to TouchNet and reading your balance. This takes about 20 seconds.');
  if (!hasLogin) {
    return notice('Your school login is missing. In Cloudflare, open this app, then Settings, then Variables and Secrets, and add SCHOOL_USERNAME and SCHOOL_PASSWORD as secrets. Then tap Refresh.', 'problem');
  }
  if (problem) return notice(problem.message, 'problem');
  if (!settings) return notice(`${current ? '' : 'Tap Refresh to read your balance. '}Fill in the semester settings below to see what you can spend each week.`);
  if (plan.phase === 'over') return notice(`This semester ended ${day(settings.lastDay)}. Enter the next one under Semester settings.`);
  notice(null);
}

function setTile(id, value, sub) {
  $(id).textContent = value;
  $(`${id}-sub`).textContent = sub;
}

// Spent this week, out of the current weekly amount (what the week started with) or the ideal one (an even split of the semester).
function renderWeek() {
  const { week, settings, plan } = state;
  $('this-week').hidden = !week;
  if (!week) return;
  const left = week.allowanceCents - week.spentCents;
  const sunday = new Date(`${week.startDay}T12:00:00Z`);
  sunday.setUTCDate(sunday.getUTCDate() + 7 - sunday.getUTCDay());
  const ends = sunday.toISOString().slice(0, 10) > settings.lastDay ? `Ends ${day(settings.lastDay)}` : 'New week on Sunday';
  $('spent').textContent = money(week.spentCents);
  $('allowance').textContent = money(week.allowanceCents);
  $('ideal-week').textContent = money(plan.idealWeekCents);
  $('week-bar').value = left < 0 ? 100 : week.allowanceCents ? (week.spentCents / week.allowanceCents) * 100 : 0;
  $('this-week').classList.toggle('is-over', left < 0);
  const compare = (cents, name) => {
    const text = document.createElement('b');
    text.textContent = `${money(Math.abs(cents))} ${cents < 0 ? 'over' : 'left'}`;
    text.classList.toggle('over', cents < 0);
    return [text, ` (${name})`];
  };
  if (week.upcoming) {
    $('this-week-sub').replaceChildren(`Starts ${day(week.startDay, { weekday: 'long', month: 'short', day: 'numeric' })}`);
    return;
  }
  const since = week.since === week.startDay ? '' : `, counted since ${day(week.since, { weekday: 'long', month: 'short', day: 'numeric' })}`;
  $('this-week-sub').replaceChildren(...compare(left, 'current'), ', ', ...compare(plan.idealWeekCents - week.spentCents, 'ideal'), `. ${ends}${since}.`);
}

function render() {
  const { settings, current, plan } = state;
  $('page').removeAttribute('aria-busy');
  $('balance').textContent = current ? money(current.cents) : 'No balance yet';
  $('balance').classList.toggle('balance--none', !current);
  $('when').textContent = current ? when(current.at) : 'It updates by itself at 9 AM and 9 PM.';
  $('refresh').disabled = working || state.updating;
  renderNotice();

  const live = plan && plan.phase !== 'over';
  $('tiles').hidden = !live;
  $('chart-panel').hidden = !settings;
  if (live) {
    renderWeek();
    const last = day(settings.lastDay);
    const weeks = Math.floor(plan.daysLeft / 7);
    if (plan.weekCents === undefined) setTile('week', '–', 'after the first update');
    else if (plan.daysLeft < 7) setTile('week', money(plan.weekCents), `in total until ${last}`);
    // the same number as in the tracker, so it holds still during the week
    else setTile('week', money(state.week && !state.week.upcoming ? state.week.allowanceCents : plan.weekCents), `a week until ${last}`);
    setTile('ideal', money(plan.idealWeekCents), `a week from ${day(settings.firstDay)}`);
    if (plan.daysLeft === 0) setTile('left', 'Last day', 'of the semester');
    else setTile('left', weeks ? count(weeks, 'week') : count(plan.daysLeft, 'day'),
      plan.phase === 'before' ? `starting ${day(settings.firstDay)}` : weeks ? count(plan.daysLeft, 'day') : `until ${last}`);
  }
  if (settings) {
    const ahead = plan.aheadCents;
    $('pace').textContent = plan.phase !== 'during' || ahead === undefined
      ? `${day(settings.firstDay)} to ${day(settings.lastDay, { month: 'short', day: 'numeric', year: 'numeric' })}`
      : Math.abs(ahead) < 100 ? 'Right on the ideal pace.'
        : `${money(Math.abs(ahead))} ${ahead > 0 ? 'more left than' : 'less left than'} the ideal pace.`;
    renderTable();
    drawChart();
  }
}

function renderTable() {
  const { daily, settings } = state;
  $('table-details').hidden = !daily.length;
  $('rows').replaceChildren(...daily.map((d, i) => {
    const row = document.createElement('tr');
    const spent = (i ? daily[i - 1].cents : settings.startCents) - d.cents;
    const head = document.createElement('th');
    head.scope = 'row';
    head.textContent = day(d.date, { weekday: 'short', month: 'short', day: 'numeric' });
    row.append(head, ...[money(d.cents), spent > 0 ? money(spent) : spent < 0 ? `+${money(-spent)}` : '–'].map(text => {
      const td = document.createElement('td');
      td.textContent = text;
      return td;
    }));
    return row;
  }).reverse());
}

/* ---------- Chart ---------- */

function svg(tag, attrs = {}, text) {
  const el = document.createElementNS('http://www.w3.org/2000/svg', tag);
  for (const [k, v] of Object.entries(attrs)) el.setAttribute(k, v);
  if (text !== undefined) el.textContent = text;
  return el;
}

let chartWidth = 0;
const HEIGHT = 240;
const PAD = { top: 14, right: 14, bottom: 28, left: 46 };

function drawChart() {
  const { settings, daily, totalDays } = state;
  if (!settings || !chartWidth) return;
  const top = Math.max(settings.startCents, ...daily.map(d => d.cents));
  const step = [100, 200, 500, 1000, 2000, 2500, 5000, 10000, 20000, 25000, 50000, 100000, 250000].find(s => top / s <= 4) ?? 500000;
  const max = Math.ceil(top / step) * step;
  const x = d => PAD.left + (d / totalDays) * (chartWidth - PAD.left - PAD.right);
  const y = c => PAD.top + (1 - Math.max(0, c) / max) * (HEIGHT - PAD.top - PAD.bottom);

  const latest = daily.at(-1);
  const root = svg('svg', {
    viewBox: `0 0 ${chartWidth} ${HEIGHT}`, width: chartWidth, height: HEIGHT, role: 'img',
    'aria-label': latest ? `Balance by day. ${money(settings.startCents)} at the start, ${money(latest.cents)} on ${day(latest.date)}.` : 'No readings yet.',
  });
  for (let c = 0; c <= max; c += step) {
    root.append(svg('line', { class: 'grid', x1: PAD.left, x2: chartWidth - PAD.right, y1: y(c), y2: y(c) }),
      svg('text', { class: 'tick', x: PAD.left - 8, y: y(c) + 4, 'text-anchor': 'end' }, `$${(c / 100).toLocaleString('en-US')}`));
  }
  root.append(svg('text', { class: 'tick', x: PAD.left, y: HEIGHT - 8 }, day(settings.firstDay)),
    svg('text', { class: 'tick', x: chartWidth - PAD.right, y: HEIGHT - 8, 'text-anchor': 'end' }, day(settings.lastDay)));
  root.append(svg('line', { class: 'ideal', x1: x(0), y1: y(settings.startCents), x2: x(totalDays), y2: y(0) }));

  const hover = svg('g', { class: 'hover' });
  if (daily.length) {
    const points = daily.map(d => `${x(d.day).toFixed(1)},${y(d.cents).toFixed(1)}`);
    if (points.length > 1) {
      root.append(svg('path', { class: 'area', d: `M${x(daily[0].day)},${y(0)}L${points.join('L')}L${x(latest.day)},${y(0)}Z` }),
        svg('path', { class: 'line', d: `M${points.join('L')}` }));
    }
    root.append(svg('circle', { class: 'dot', cx: x(latest.day), cy: y(latest.cents), r: 5 }), hover);
  }

  const tip = document.createElement('div');
  tip.className = 'tip';
  tip.hidden = true;
  let at = daily.length - 1;
  function show(index) {
    at = Math.min(Math.max(index, 0), daily.length - 1);
    const d = daily[at];
    const ideal = Math.round(settings.startCents * (1 - d.day / totalDays));
    hover.replaceChildren(svg('line', { class: 'cross', x1: x(d.day), x2: x(d.day), y1: PAD.top, y2: HEIGHT - PAD.bottom }),
      svg('circle', { class: 'dot', cx: x(d.day), cy: y(d.cents), r: 5 }));
    const lines = [['strong', money(d.cents)], ['span', day(d.date, { weekday: 'short', month: 'short', day: 'numeric' })], ['span', `Ideal pace ${money(ideal)}`]];
    tip.replaceChildren(...lines.map(([tag, text]) => Object.assign(document.createElement(tag), { textContent: text })));
    tip.hidden = false;
    // keeps the box inside the chart: its left edge slides from 0% to 100% of its own width
    const share = x(d.day) / chartWidth;
    tip.style.left = `${share * 100}%`;
    tip.style.transform = `translateX(${-share * 100}%)`;
  }
  const hide = () => { hover.replaceChildren(); tip.hidden = true; };
  if (daily.length) {
    root.setAttribute('tabindex', '0');
    root.addEventListener('pointermove', event => {
      const target = ((event.offsetX - PAD.left) / (chartWidth - PAD.left - PAD.right)) * totalDays;
      show(daily.reduce((best, d, i) => (Math.abs(d.day - target) < Math.abs(daily[best].day - target) ? i : best), 0));
    });
    root.addEventListener('pointerleave', hide);
    root.addEventListener('focus', () => { if (root.matches(':focus-visible')) show(at); });
    root.addEventListener('blur', hide);
    root.addEventListener('keydown', event => {
      const move = { ArrowLeft: -1, ArrowRight: 1 }[event.key];
      if (event.key === 'Escape') hide();
      if (move) { event.preventDefault(); show(at + move); }
    });
  }
  const legend = document.createElement('p');
  legend.className = 'legend';
  for (const [kind, text] of [['line', 'Balance'], ['ideal', 'Ideal pace']]) {
    const item = document.createElement('span');
    const key = svg('svg', { width: 20, height: 8, 'aria-hidden': 'true' });
    key.append(svg('line', { class: kind, x1: 1, x2: 19, y1: 4, y2: 4 }));
    item.append(key, text);
    legend.append(item);
  }
  $('chart').replaceChildren(root, tip, legend);
}

new ResizeObserver(([entry]) => {
  const width = Math.floor(entry.contentRect.width);
  if (width === chartWidth) return;
  chartWidth = width;
  if (state) drawChart();
}).observe($('chart'));

/* ---------- Actions ---------- */

function fillForm() {
  const s = state.settings;
  $('start').value = s ? (s.startCents / 100).toFixed(2) : '';
  $('first').value = s?.firstDay ?? '';
  $('last').value = s?.lastDay ?? '';
}

async function load() {
  try {
    const next = await api('/api/state');
    if (!next) return;
    const isFirst = !state;
    state = next;
    if (isFirst) {
      fillForm();
      if (!state.settings || state.plan.phase === 'over') $('settings').open = true;
    }
    render();
    if (state.updating && !working) setTimeout(load, 5000);
  } catch (err) {
    if (!state) $('when').textContent = '';
    notice(navigator.onLine ? err.message : "You're offline. This page needs the internet.", 'problem');
  }
}

$('refresh').addEventListener('click', async () => {
  working = true;
  render();
  try {
    const next = await api('/api/refresh', 'POST', {});
    working = false;
    if (!next) return;
    state = next;
    render();
    if (state.updating) setTimeout(load, 5000);
  } catch {
    // the phone may have slept while waiting; the update may still have finished
    working = false;
    render();
    load();
  }
});

$('form').addEventListener('submit', async event => {
  event.preventDefault();
  $('form-error').textContent = '';
  $('save').disabled = true;
  try {
    const next = await api('/api/settings', 'PUT', {
      start: $('start').value.replace(/[$,\s]/g, ''), firstDay: $('first').value, lastDay: $('last').value,
    });
    if (!next) return;
    state = next;
    fillForm();
    render();
    $('settings').open = false;
    $('settings').querySelector('summary').focus();
  } catch (err) {
    $('form-error').textContent = err.message;
  } finally {
    $('save').disabled = false;
  }
});

document.addEventListener('visibilitychange', () => { if (!document.hidden && !working) load(); });
load();
