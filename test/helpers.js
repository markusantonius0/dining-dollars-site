// A stand-in for Cloudflare: a real SQLite database behind D1's methods, and a pretend browser.
import { DatabaseSync } from 'node:sqlite';

export function fakeD1() {
  const db = new DatabaseSync(':memory:');
  const prepare = (sql, args = []) => ({
    bind: (...a) => prepare(sql, a),
    all: async () => ({ results: db.prepare(sql).all(...args).map(r => ({ ...r })) }),
    first: async () => { const r = db.prepare(sql).get(...args); return r ? { ...r } : null; },
    run: async () => ({ meta: { changes: Number(db.prepare(sql).run(...args).changes) } }),
  });
  return { prepare: sql => prepare(sql), batch: async list => { for (const s of list) await s.run(); } };
}

// answers: what each browser run returns, in order (the last one repeats)
export function fakeEnv(...answers) {
  const runs = [];
  return {
    runs, DB: fakeD1(), SCHOOL_USERNAME: 'student@example.edu', SCHOOL_PASSWORD: 'pa"ss`${1}\\word',
    BROWSER: {
      async script(code, options) {
        runs.push({ code, options });
        const a = answers[Math.min(runs.length, answers.length) - 1];
        if (typeof a === 'function') return a();
        return a instanceof Response ? a.clone() : Response.json({ success: true, result: a });
      },
    },
  };
}
