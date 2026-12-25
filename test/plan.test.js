import test from 'node:test';
import assert from 'node:assert/strict';
import { makeWeek, isUpdateHour, localDate, makePlan, parseSettings } from '../src/plan.js';

const term = { startCents: 16000, firstDay: '2027-01-04', lastDay: '2027-04-26' }; // 16 weeks

test('dates are the school\'s, not UTC', () => {
  assert.equal(localDate(Date.parse('2026-12-25T03:00:00Z')), '2026-12-24');
});

test('updates land on 9 AM and 9 PM in winter and summer, once each', () => {
  const hits = day => [2, 3, 14, 15].filter(h => isUpdateHour(Date.parse(`${day}T${String(h).padStart(2, '0')}:00:00Z`)));
  assert.deepEqual(hits('2027-01-15'), [3, 15]);
  assert.deepEqual(hits('2027-07-15'), [2, 14]);
});

test('settings: good ones become cents, bad ones say why', () => {
  assert.deepEqual(parseSettings({ start: '160.10', firstDay: '2027-01-11', lastDay: '2027-05-07' }).settings,
    { startCents: 16010, firstDay: '2027-01-11', lastDay: '2027-05-07' });
  const ok = { start: 160, firstDay: '2027-01-11', lastDay: '2027-05-07' };
  for (const bad of [null, {}, { ...ok, start: '' }, { ...ok, start: 0 }, { ...ok, start: 'abc' }, { ...ok, start: 1e9 },
    { ...ok, firstDay: '2027-02-30' }, { ...ok, lastDay: '1/2/27' }, { ...ok, lastDay: '2027-01-11' }, { ...ok, lastDay: '2029-01-01' }]) {
    assert.ok(parseSettings(bad).error, JSON.stringify(bad));
  }
});

test('during the semester', () => {
  const p = makePlan(term, 9000, '2027-03-01'); // halfway: 8 weeks left
  assert.deepEqual(p, { phase: 'during', idealWeekCents: 1000, daysLeft: 56, weeksLeft: 8, paceCents: 8000, weekCents: 1125, aheadCents: 1000 });
});

test('last week and last day: the week\'s allowance is what is left, never more', () => {
  assert.equal(makePlan(term, 900, '2027-04-22').weekCents, 900);
  assert.equal(makePlan(term, 900, '2027-04-26').weekCents, 900);
  assert.equal(makePlan(term, 900, '2027-04-26').daysLeft, 0);
});

test('before it starts, after it ends, no reading, no settings, negative balance', () => {
  assert.equal(makePlan(term, 16000, '2026-12-20').weekCents, 1000);
  assert.equal(makePlan(term, 16000, '2026-12-20').phase, 'before');
  assert.deepEqual(makePlan(term, 1, '2027-04-27'), { phase: 'over', idealWeekCents: 1000 });
  assert.equal(makePlan(term, null, '2027-03-01').weekCents, undefined);
  assert.equal(makePlan(null, 100, '2027-03-01'), null);
  assert.equal(makePlan(term, -500, '2027-03-01').weekCents, 0);
});

// 2027-03-01 is a Monday, so its week started on Sunday, Feb 28. Eight weeks and a day are left then.
const at = (date, cents) => ({ date, cents });
const week = (readings, today, current = readings.at(-1)?.cents ?? null) => makeWeek(term, readings.filter(r => r.date >= term.firstDay && r.date <= today), today, current);

test('spent this week, and the weekly amount holds still while money is spent', () => {
  const readings = [at('2027-02-26', 9200), at('2027-02-27', 8143), at('2027-02-28', 8143), at('2027-03-01', 7900), at('2027-03-03', 7443)];
  assert.deepEqual(week(readings.slice(0, 4), '2027-03-01'), { startDay: '2027-02-28', since: '2027-02-28', allowanceCents: 1000, spentCents: 243 });
  assert.deepEqual(week(readings, '2027-03-06'), { startDay: '2027-02-28', since: '2027-02-28', allowanceCents: 1000, spentCents: 700 });
  // on Sunday it starts over, from what is left
  assert.deepEqual(week(readings, '2027-03-07'), { startDay: '2027-03-07', since: '2027-03-03', allowanceCents: 1042, spentCents: 0 });
});

test('before the semester, the current amount is what the balance now allows, not the planned start', () => {
  assert.deepEqual(week([at('2026-12-25', 1)], '2026-12-25', 1), { startDay: '2027-01-04', since: '2027-01-04', allowanceCents: 0, spentCents: 0, upcoming: true });
  assert.equal(week([], '2026-12-25', 16000).allowanceCents, 1000);
  assert.equal(week([], '2026-12-25', null), null);
});

test('money the school adds raises the current amount and is not counted as spending', () => {
  // the first week: a cent left over, then the new balance arrives
  assert.deepEqual(week([at('2027-01-04', 1)], '2027-01-04'), { startDay: '2027-01-04', since: '2027-01-04', allowanceCents: 0, spentCents: 0 });
  assert.deepEqual(week([at('2027-01-04', 1), at('2027-01-05', 16000), at('2027-01-06', 15500)], '2027-01-06'), { startDay: '2027-01-04', since: '2027-01-04', allowanceCents: 1000, spentCents: 500 });
  assert.equal(week([at('2027-02-27', 8143), at('2027-03-01', 7143), at('2027-03-02', 12143), at('2027-03-03', 11643)], '2027-03-03').spentCents, 1500);
});

test('says since when it counts if it did not see the start of the week', () => {
  assert.equal(week([at('2027-03-03', 8000), at('2027-03-04', 7900)], '2027-03-04').since, '2027-03-03');
  assert.equal(week([at('2027-02-25', 8000), at('2027-03-04', 7900)], '2027-03-04').since, '2027-02-25');
  // a reading from weeks ago says nothing about this week
  assert.equal(week([at('2027-02-01', 12000), at('2027-03-04', 7900)], '2027-03-04').spentCents, 0);
  assert.equal(week([at('2027-02-01', 12000)], '2027-03-04'), null);
});

test('last week, and after the semester', () => {
  assert.equal(week([at('2027-04-24', 900), at('2027-04-26', 500)], '2027-04-26').allowanceCents, 900);
  assert.equal(week([at('2027-04-26', 500)], '2027-04-27'), null);
  assert.equal(makeWeek(null, [at('2027-01-05', 1)], '2027-01-06', 1), null);
});
