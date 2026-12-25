// Routes and the scheduled update. index.js gives it the page's files; tests call it directly.
import { BalanceError, readBalance } from './balance.js';
import { daysBetween, isUpdateHour, localDate, makePlan, makeWeek, parseSettings } from './plan.js';
import { createStore } from './store.js';

const SECURITY_HEADERS = {
  'X-Content-Type-Options': 'nosniff',
  'Referrer-Policy': 'same-origin',
  'X-Frame-Options': 'DENY',
  'X-Robots-Tag': 'noindex',
  'Strict-Transport-Security': 'max-age=31536000',
  'Content-Security-Policy':
    "default-src 'none'; script-src 'self'; style-src 'self' https://fonts.googleapis.com; " +
    "font-src https://fonts.gstatic.com; img-src 'self'; connect-src 'self'; manifest-src 'self'; " +
    "base-uri 'none'; form-action 'none'; frame-ancestors 'none'",
};
const MAX_BODY = 2_000;
const DAY_MS = 86_400_000;

const json = (body, status = 200) => new Response(JSON.stringify(body), {
  status, headers: { 'Content-Type': 'application/json; charset=utf-8', 'Cache-Control': 'no-store', ...SECURITY_HEADERS },
});

async function update(env, { manual, now }) {
  const store = createStore(env.DB);
  const { problem } = await store.load();
  // A wrong password must not be sent again and again: that can lock the school account.
  if (!manual && problem?.code === 'rejected') return { ok: false, skipped: 'rejected' };
  if (!await store.lock(now)) return { ok: false, busy: true };
  try {
    const cents = await readBalance(env);
    await store.saveReading(Date.now(), cents);
    return { ok: true };
  } catch (err) {
    const known = err instanceof BalanceError;
    if (!known) console.error(JSON.stringify({ event: 'update_error', name: err?.name }));
    await store.saveProblem({
      code: known ? err.code : 'error', message: known ? err.message : 'Something went wrong. Try again in a few minutes.', at: now,
    });
    return { ok: false };
  } finally {
    await store.unlock();
  }
}

async function state(env, now) {
  const store = createStore(env.DB);
  const [{ settings, problem, lock }, current] = await Promise.all([store.load(), store.latest()]);
  const today = localDate(now);
  let readings = [];
  if (settings) {
    // a day early, then cut to the local dates of the semester
    const from = Date.parse(`${settings.firstDay}T00:00:00Z`) - DAY_MS;
    readings = (await store.since(from))
      .map(r => ({ ...r, date: localDate(r.at) }))
      .filter(r => r.date >= settings.firstDay && r.date <= settings.lastDay);
  }
  // the chart shows one point a day: the day's last reading
  const daily = [...new Map(readings.map(r => [r.date, { date: r.date, day: daysBetween(settings.firstDay, r.date), cents: r.cents }])).values()];
  return {
    today, settings, current, daily, problem,
    plan: makePlan(settings, current?.cents ?? null, today),
    week: makeWeek(settings, readings, today, current?.cents ?? null),
    totalDays: settings ? daysBetween(settings.firstDay, settings.lastDay) : null,
    updating: store.isLocked(lock, now),
    hasLogin: Boolean(env.SCHOOL_USERNAME?.trim() && env.SCHOOL_PASSWORD),
  };
}

async function sendFile(request, { body, type }) {
  // the page shows the address it was opened at, whatever that is
  const text = typeof body === 'string' && body.replaceAll('<!--ADDRESS-->', () => new URL(request.url).hostname);
  const data = text ? new TextEncoder().encode(text) : body;
  const hash = new Uint8Array(await crypto.subtle.digest('SHA-256', data));
  const etag = `"${[...hash.slice(0, 10)].map(b => b.toString(16).padStart(2, '0')).join('')}"`;
  const headers = { 'Content-Type': type, 'Cache-Control': 'private, no-cache', ETag: etag, ...SECURITY_HEADERS };
  const sent = (request.headers.get('If-None-Match') ?? '').split(',').map(t => t.trim().replace(/^W\//, ''));
  if (sent.includes(etag)) return new Response(null, { status: 304, headers });
  return new Response(request.method === 'HEAD' ? null : data, { headers });
}

// files: { '/': { body, type }, ... }, lockedPage: HTML shown while nobody is signed in
export function createApp({ files, lockedPage }) {
  async function route(request, env) {
    const { pathname, origin } = new URL(request.url);
    const { method } = request;
    if (method === 'GET' || method === 'HEAD') {
      if (pathname === '/api/state') return json(await state(env, Date.now()));
      return Object.hasOwn(files, pathname) ? sendFile(request, files[pathname]) : json({ error: 'Not found' }, 404);
    }
    // changes only from this site's own page
    if (request.headers.get('Origin') !== origin) return json({ error: 'Not allowed' }, 403);
    if (method === 'POST' && pathname === '/api/refresh') {
      const result = await update(env, { manual: true, now: Date.now() });
      return json({ ...await state(env, Date.now()), result });
    }
    if (method === 'PUT' && pathname === '/api/settings') {
      const text = await request.text();
      let body = null;
      try { body = text.length <= MAX_BODY ? JSON.parse(text) : null; } catch { /* parseSettings says what's missing */ }
      const { settings, error } = parseSettings(body);
      if (error) return json({ error }, 400);
      await createStore(env.DB).saveSettings(settings);
      return json(await state(env, Date.now()));
    }
    return json({ error: 'Not found' }, 404);
  }

  return {
    async fetch(request, env, ctx) {
      // Cloudflare sets ctx.access only when Access has signed the visitor in. Without it, show nothing.
      if (!ctx.access) {
        return new Response(lockedPage, {
          status: 403,
          headers: {
            'Content-Type': 'text/html; charset=utf-8', 'Cache-Control': 'no-store', ...SECURITY_HEADERS,
            'Content-Security-Policy': "default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'",
          },
        });
      }
      try {
        return await route(request, env);
      } catch (err) {
        console.error(JSON.stringify({ event: 'request_error', name: err?.name, message: String(err?.message).slice(0, 200) }));
        return json({ error: 'Something went wrong. Try again in a minute.' }, 500);
      }
    },
    async scheduled(controller, env) {
      if (!isUpdateHour(controller.scheduledTime)) return;
      const result = await update(env, { manual: false, now: Date.now() });
      console.log(JSON.stringify({ event: 'scheduled_update', ...result }));
    },
  };
}
