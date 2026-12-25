// Local preview with made-up data: npm run dev, then open http://localhost:8788
// The pretend browser takes two seconds and spends a little each time. Nothing here is deployed.
import app from '../src/index.js';

const DAY = 86_400_000;
const START = 20000;
let cents = 12000;
let ready = null;

async function sample(db, scenario) {
  const iso = ms => new Date(ms).toISOString().slice(0, 10);
  const now = Date.now();
  await db.batch([
    db.prepare('DROP TABLE IF EXISTS kv'), db.prepare('DROP TABLE IF EXISTS readings'),
    db.prepare('CREATE TABLE kv (key TEXT PRIMARY KEY, value TEXT NOT NULL)'),
    db.prepare('CREATE TABLE readings (at INTEGER PRIMARY KEY, cents INTEGER NOT NULL)'),
  ]);
  if (scenario === 'new') return;
  const first = scenario === 'before' ? now + 16 * DAY : now - 48 * DAY;
  const last = scenario === 'over' ? now - 2 * DAY : now + 64 * DAY;
  let balance = START;
  const rows = [];
  for (let d = 0; d < 48; d += 1) {
    if (d % 3 === 1) balance -= 200 + ((d * 137) % 370);
    rows.push(db.prepare('INSERT INTO readings VALUES (?1, ?2)').bind(now - (48 - d) * DAY, balance));
  }
  cents = balance;
  await db.batch([...rows,
    db.prepare("INSERT INTO kv VALUES ('settings', ?1)").bind(JSON.stringify({ startCents: START, firstDay: iso(first), lastDay: iso(last) }))]);
}

export default {
  async fetch(request, env, ctx) {
    const url = new URL(request.url);
    if (url.pathname === '/dev') { // /dev?new, /dev?over, /dev?before, /dev?sample
      ready = sample(env.DB, url.search.slice(1));
      await ready;
      return Response.redirect(url.origin, 302);
    }
    ready ??= sample(env.DB, 'sample');
    await ready;
    const fake = {
      ...env, SCHOOL_USERNAME: 'student', SCHOOL_PASSWORD: 'sample',
      BROWSER: {
        async script() {
          await new Promise(r => setTimeout(r, 2000));
          cents -= 325;
          return Response.json({ success: true, result: { ok: true, text: `$${(cents / 100).toFixed(2)}` } });
        },
      },
    };
    return app.fetch(request, fake, url.searchParams.has('locked') ? {} : { access: { aud: 'dev' } });
  },
};
