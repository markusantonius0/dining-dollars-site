// The page on a PC (C#) must work out the same numbers as the website (src/app.js). 400 made-up semesters, compared.
import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { createApp } from '../../src/app.js';
import { createStore } from '../../src/store.js';
import { fakeD1 } from '../../test/helpers.js';

const OUT = path.join(path.dirname(fileURLToPath(import.meta.url)), '..', 'out');
const DAY = 86_400_000;
let seed = 7;
const pick = n => (seed = (seed * 48271) % 2147483647) % n;
const iso = ms => new Date(ms).toISOString().slice(0, 10);

const cases = Array.from({ length: 400 }, (_, i) => {
  const now = Date.UTC(2026, 11, 1) + pick(400 * 24 * 60) * 60_000;
  const first = now + (pick(200) - 150) * DAY;
  return {
    now, settings: i % 10 === 0 ? null : { startCents: 1 + pick(60_000), firstDay: iso(first), lastDay: iso(first + (1 + pick(200)) * DAY) },
    readings: Array.from({ length: pick(40) }, (_, k) => [first + (k * 13 - 20) * 3_600_000 + pick(1000), pick(30_000) - 500]),
  };
});
fs.writeFileSync(path.join(OUT, 'cases.json'), JSON.stringify(cases));
const here = execFileSync(path.join(OUT, 'Tests.exe'), ['--state', path.join(OUT, 'cases.json')], { encoding: 'utf8' }).trim().split(/\r?\n/).map(l => JSON.parse(l));

const realNow = Date.now;
const app = createApp({ files: {}, lockedPage: '' });
for (const [i, c] of cases.entries()) {
  const DB = fakeD1();
  const store = createStore(DB);
  if (c.settings) await store.saveSettings(c.settings);
  for (const [at, cents] of c.readings) await store.saveReading(at, cents);
  Date.now = () => c.now;
  const reply = await app.fetch(new Request('https://x.test/api/state'), { DB, SCHOOL_USERNAME: 'a', SCHOOL_PASSWORD: 'b' }, { access: {} });
  Date.now = realNow;
  assert.deepEqual(here[i], await reply.json(), `case ${i}: ${JSON.stringify(c)}`);
}
console.log(`same numbers in ${cases.length} semesters`);
