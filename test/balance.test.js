import test from 'node:test';
import assert from 'node:assert/strict';
import { buildScript, parseAmount, readBalance } from '../src/balance.js';
import { fakeEnv } from './helpers.js';

const ok = { ok: true, text: ' $12.34 ' };
const dropped = { ok: false, code: 'failed', step: 'open', sentLogin: false, kind: 'net::ERR_CONNECTION_RESET' };
console.error = () => {};

test('amounts', () => {
  for (const [text, cents] of [['$12.34', 1234], ['$1,234.56', 123456], ['0.01', 1], ['($2.50)', -250], ['-$2.50', -250], ['$0.00', 0], ['n/a', null], ['', null]]) {
    assert.equal(parseAmount(text), cents, text);
  }
});

test('the script is valid code with the login safely inside, whatever characters it has', async () => {
  const typed = {};
  const locator = sel => ({
    filter: () => locator('row'), locator: () => locator('amount'), first: () => locator('amount'),
    isVisible: async () => (sel === 'amount' ? Boolean(typed.sent) : sel === '#passwordInput' && !typed.sent),
    innerText: async () => '$42.10',
  });
  const page = {
    locator, url: () => 'https://secure.touchnet.net/C23265_oneweb/Deposit', goto: async () => {}, waitForLoadState: async () => {},
    waitForTimeout: async () => {}, fill: async (sel, v) => { typed[sel] = v; }, click: async () => { typed.sent = true; },
  };
  const env = fakeEnv();
  const script = (0, eval)(`(${buildScript(env.SCHOOL_USERNAME, env.SCHOOL_PASSWORD)})`);
  assert.deepEqual(await script({ page, browser: { close: async () => {} } }), { ok: true, text: '$42.10' });
  assert.equal(typed['#userNameInput'], env.SCHOOL_USERNAME);
  assert.equal(typed['#passwordInput'], env.SCHOOL_PASSWORD);
});

const waits = [];
const wait = async ms => { waits.push(ms); };

test('reads the balance; a dropped connection is tried again, up to four times', async () => {
  assert.equal(await readBalance(fakeEnv(ok)), 1234);
  const env = fakeEnv(dropped, dropped, dropped, ok);
  assert.equal(await readBalance(env, wait), 1234);
  assert.equal(env.runs.length, 4);
  assert.ok(waits.length === 3 && waits.every(ms => ms > 9000 && ms <= 11000), String(waits)); // the free plan's pace
  const down = fakeEnv(dropped, dropped, dropped, dropped, ok);
  await assert.rejects(readBalance(down, wait), { code: 'failed' });
  assert.equal(down.runs.length, 4);
});

test('every browser is closed right away, so it does not use up the free minutes', async () => {
  const closed = [];
  const answer = body => new Response(JSON.stringify({ success: true, result: body }), { headers: { 'cf-browser-session-id': 's' } });
  const env = fakeEnv(answer(dropped), answer(ok));
  env.BROWSER.closeSession = async id => { closed.push(id); };
  await readBalance(env, wait);
  assert.deepEqual(closed, ['s', 's']);
});

test('busy for a moment waits; used up for the day says until when', async () => {
  const busy = seconds => () => new Response('{}', { status: 429, headers: { 'Retry-After': String(seconds) } });
  const env = fakeEnv(busy(12), ok);
  assert.equal(await readBalance(env, wait), 1234);
  assert.equal(waits.at(-1), 12000);
  const spent = fakeEnv(busy(68713), ok);
  await assert.rejects(readBalance(spent, wait), err => err.code === 'limit' && /used up for today. It works again \w+day/.test(err.message) && /\d (AM|PM)/.test(err.message));
  assert.equal(spent.runs.length, 1);
});

test('a login that was sent is never sent again', async () => {
  for (const answer of [{ ok: false, code: 'rejected' }, { ...dropped, sentLogin: true }, { ok: false, code: 'stuck' }]) {
    const env = fakeEnv(answer);
    await assert.rejects(readBalance(env));
    assert.equal(env.runs.length, 1);
  }
});

test('no error shown or logged contains the login', async () => {
  const logged = [];
  const old = console.error;
  console.error = (...a) => logged.push(a.join(' '));
  const quote = () => Response.json({ success: false, errors: [{ message: `bad ${fakeEnv().SCHOOL_PASSWORD}` }] }, { status: 422 });
  for (const answer of [quote, () => { throw new Error(fakeEnv().SCHOOL_PASSWORD); }, () => new Response('x', { status: 429 }), new Response('<html>', { status: 200 })]) {
    const env = fakeEnv(answer);
    const err = await readBalance(env, wait).then(() => null, e => e);
    assert.ok(err?.code);
    for (const s of [err.message, ...logged]) assert.ok(!s.includes(env.SCHOOL_PASSWORD) && !s.includes(env.SCHOOL_USERNAME));
  }
  console.error = old;
});

test('without a login it says so and opens no browser', async () => {
  const env = { ...fakeEnv(ok), SCHOOL_PASSWORD: '' };
  await assert.rejects(readBalance(env), { code: 'no-login' });
  assert.equal(env.runs.length, 0);
});
