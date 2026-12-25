// Settings, readings and the update state, in the D1 database.
const LOCK_MS = 3 * 60_000;

export function createStore(db) {
  const setup = () => db.batch([
    db.prepare('CREATE TABLE IF NOT EXISTS kv (key TEXT PRIMARY KEY, value TEXT NOT NULL)'),
    db.prepare('CREATE TABLE IF NOT EXISTS readings (at INTEGER PRIMARY KEY, cents INTEGER NOT NULL)'),
  ]);
  // Makes the tables the first time they are needed, so there is no setup step.
  async function run(work) {
    try {
      return await work();
    } catch (err) {
      if (!/no such table/i.test(String(err?.message))) throw err;
      await setup();
      return work();
    }
  }
  const put = (key, value) => db
    .prepare('INSERT INTO kv (key, value) VALUES (?1, ?2) ON CONFLICT(key) DO UPDATE SET value = excluded.value')
    .bind(key, JSON.stringify(value));
  const drop = key => db.prepare('DELETE FROM kv WHERE key = ?1').bind(key);

  return {
    // { settings, problem, lock }
    load: () => run(async () => {
      const { results } = await db.prepare('SELECT key, value FROM kv').all();
      const map = Object.fromEntries(results.map(r => [r.key, JSON.parse(r.value)]));
      return { settings: map.settings ?? null, problem: map.problem ?? null, lock: map.lock ?? 0 };
    }),
    latest: () => run(() => db.prepare('SELECT at, cents FROM readings ORDER BY at DESC LIMIT 1').first()),
    since: ms => run(async () => (await db.prepare('SELECT at, cents FROM readings WHERE at >= ?1 ORDER BY at').bind(ms).all()).results),
    saveSettings: settings => run(() => put('settings', settings).run()),
    saveReading: (at, cents) => run(() => db.batch([
      db.prepare('INSERT OR REPLACE INTO readings (at, cents) VALUES (?1, ?2)').bind(at, cents), drop('problem'),
    ])),
    saveProblem: problem => run(() => put('problem', problem).run()),
    // One update at a time. A lock left by a run that died is taken over after 3 minutes.
    lock: now => run(async () => {
      const { meta } = await db.prepare(
        `INSERT INTO kv (key, value) VALUES ('lock', ?1)
         ON CONFLICT(key) DO UPDATE SET value = excluded.value WHERE CAST(kv.value AS INTEGER) < ?2`,
      ).bind(String(now), now - LOCK_MS).run();
      return meta.changes === 1;
    }),
    unlock: () => run(() => drop('lock').run()),
    isLocked: (lock, now) => lock > now - LOCK_MS,
  };
}
