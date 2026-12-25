import test from 'node:test';
import assert from 'node:assert/strict';
import { createApp } from '../src/app.js';
import { fakeEnv } from './helpers.js';

const SITE = 'https://dining.example.com';
const app = createApp({ files: { '/': { body: '<h1>page</h1>', type: 'text/html' } }, lockedPage: 'LOCKED' });
const signedIn = { access: { aud: 'x' } };
const good = { ok: true, text: '$80.00' };
const settings = { start: '160', firstDay: '2020-01-01', lastDay: '2020-04-01' };
console.log = console.error = () => {};

const call = (env, path, { method = 'GET', body, ctx = signedIn, headers = {} } = {}) => app.fetch(new Request(SITE + path, {
  method, body: body && JSON.stringify(body), headers: { ...(method === 'GET' ? {} : { Origin: SITE }), ...headers },
}), env, ctx);
const at9 = { scheduledTime: Date.parse('2027-01-15T15:00:00Z') };

test('without Access every path and method gets the locked page and nothing runs', async () => {
  const env = fakeEnv(good);
  for (const [path, method] of [['/', 'GET'], ['/api/state', 'GET'], ['/api/refresh', 'POST'], ['/api/settings', 'PUT'], ['/x', 'DELETE']]) {
    const res = await call(env, path, { method, ctx: {}, headers: { 'Cf-Access-Jwt-Assertion': 'fake', 'Cf-Access-Authenticated-User-Email': 'a@b.c' } });
    assert.equal(res.status, 403);
    assert.equal(await res.text(), 'LOCKED');
  }
  assert.equal(env.runs.length, 0);
});

test('a brand new site works with an empty database', async () => {
  const s = await (await call(fakeEnv(good), '/api/state')).json();
  assert.deepEqual([s.settings, s.current, s.plan, s.problem, s.updating, s.hasLogin], [null, null, null, null, false, true]);
});

test('refresh saves the balance; settings give a plan and one chart point a day', async () => {
  const env = fakeEnv(good);
  const s = await (await call(env, '/api/refresh', { method: 'POST' })).json();
  assert.equal(s.current.cents, 8000);
  assert.equal(s.updating, false);
  const today = s.today;
  const later = `${Number(today.slice(0, 4)) + 1}${today.slice(4).replace('02-29', '02-28')}`;
  await call(env, '/api/refresh', { method: 'POST' });
  const t = await (await call(env, '/api/settings', { method: 'PUT', body: { start: 160, firstDay: today, lastDay: later } })).json();
  assert.equal(t.plan.phase, 'during');
  assert.deepEqual(t.daily, [{ date: today, day: 0, cents: 8000 }]);
});

test('bad settings are refused in words and change nothing', async () => {
  const env = fakeEnv(good);
  const res = await call(env, '/api/settings', { method: 'PUT', body: { ...settings, lastDay: '2019-01-01' } });
  assert.equal(res.status, 400);
  assert.match((await res.json()).error, /after the first day/);
  assert.equal((await (await call(env, '/api/state')).json()).settings, null);
});

test('another site cannot make changes', async () => {
  const env = fakeEnv(good);
  for (const Origin of ['https://evil.example', 'null']) {
    assert.equal((await call(env, '/api/refresh', { method: 'POST', headers: { Origin } })).status, 403);
  }
  assert.equal(env.runs.length, 0);
});

test('two refreshes at once open one browser', async () => {
  let finish;
  const env = fakeEnv(() => new Promise(r => { finish = () => r(Response.json({ success: true, result: good })); }));
  const first = call(env, '/api/refresh', { method: 'POST' });
  while (!finish) await new Promise(r => setTimeout(r, 1));
  const second = await (await call(env, '/api/refresh', { method: 'POST' })).json();
  assert.equal(second.result.busy, true);
  assert.equal(second.updating, true);
  finish();
  assert.equal((await (await first).json()).result.ok, true);
  assert.equal(env.runs.length, 1);
});

test('a wrong password stops the schedule until a refresh works', async () => {
  const env = fakeEnv({ ok: false, code: 'rejected' }, good);
  await app.scheduled(at9, env);
  await app.scheduled(at9, env);
  assert.equal(env.runs.length, 1);
  const s = await (await call(env, '/api/state')).json();
  assert.equal(s.problem.code, 'rejected');
  const t = await (await call(env, '/api/refresh', { method: 'POST' })).json();
  assert.equal(t.problem, null);
  await app.scheduled(at9, env);
  assert.equal(env.runs.length, 3);
});

test('the schedule does nothing at the other UTC hour; a failure keeps the last balance', async () => {
  const env = fakeEnv(good, { ok: false, code: 'stuck' });
  await app.scheduled({ scheduledTime: Date.parse('2027-01-15T14:00:00Z') }, env);
  assert.equal(env.runs.length, 0);
  await app.scheduled(at9, env);
  await app.scheduled(at9, env);
  const s = await (await call(env, '/api/state')).json();
  assert.equal(s.current.cents, 8000);
  assert.equal(s.problem.code, 'stuck');
  assert.equal(s.updating, false);
});

test('an unchanged page is a 304, an unknown one a 404', async () => {
  const env = fakeEnv(good);
  const etag = (await call(env, '/')).headers.get('ETag');
  assert.equal((await call(env, '/', { headers: { 'If-None-Match': `W/${etag}` } })).status, 304);
  assert.equal((await call(env, '/constructor')).status, 404);
});

test('the page shows the address it was opened at', async () => {
  const app = createApp({ files: { '/': { body: '<title><!--ADDRESS--></title><b><!--ADDRESS--></b>', type: 'text/html' } }, lockedPage: '' });
  for (const host of ['food.samsmith.com', 'dining-dollars.sam.workers.dev']) {
    const reply = await app.fetch(new Request(`https://${host}/`), fakeEnv(), { access: {} });
    assert.equal(await reply.text(), `<title>${host}</title><b>${host}</b>`);
  }
});
