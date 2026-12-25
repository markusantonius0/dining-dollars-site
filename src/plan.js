// Dates and allowance math. Money is whole cents; dates are "YYYY-MM-DD" in the school's time zone.
import { SCHOOL } from './school.js';

const DAY_MS = 86_400_000;
const MAX_START_CENTS = 1_000_000;
const MAX_DAYS = 400;

// Made once: building it for every reading would use up the free plan's 10 ms per request.
const localFormat = new Intl.DateTimeFormat('en-US', {
  timeZone: SCHOOL.timeZone, year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', hourCycle: 'h23',
});

function localParts(ms) {
  return Object.fromEntries(localFormat.formatToParts(ms).map(p => [p.type, p.value]));
}

export function localDate(ms) {
  const p = localParts(ms);
  return `${p.year}-${p.month}-${p.day}`;
}

// Cron runs on UTC, so it fires at both possible hours and this picks the right one all year.
export function isUpdateHour(ms) {
  return SCHOOL.updateHours.includes(Number(localParts(ms).hour));
}

function dayNumber(date) {
  if (typeof date !== 'string' || !/^\d{4}-\d{2}-\d{2}$/.test(date)) return null;
  const ms = Date.parse(`${date}T00:00:00Z`);
  // "2027-02-30" parses to March in some engines, so check it comes back the same
  if (Number.isNaN(ms) || new Date(ms).toISOString().slice(0, 10) !== date) return null;
  return ms / DAY_MS;
}

export function daysBetween(from, to) {
  return dayNumber(to) - dayNumber(from);
}

// Settings from the page -> { settings } or { error } with a sentence to show.
export function parseSettings(body) {
  const startCents = Math.round(Number(body?.start) * 100);
  if (body?.start === '' || body?.start == null || !Number.isFinite(startCents) || startCents <= 0 || startCents > MAX_START_CENTS) {
    return { error: 'Enter a starting balance between $0.01 and $10,000.' };
  }
  const first = dayNumber(body.firstDay);
  const last = dayNumber(body.lastDay);
  if (first === null || last === null) return { error: 'Enter the first and last day of the semester.' };
  if (last <= first) return { error: 'The last day has to be after the first day.' };
  if (last - first > MAX_DAYS) return { error: 'Those dates are more than a year apart.' };
  return { settings: { startCents, firstDay: body.firstDay, lastDay: body.lastDay } };
}

// cents may be null (no reading yet).
export function makePlan(settings, cents, today) {
  if (!settings) return null;
  const { startCents, firstDay, lastDay } = settings;
  const totalDays = daysBetween(firstDay, lastDay);
  const idealWeekCents = Math.round(startCents / (totalDays / 7));
  const untilLast = daysBetween(today, lastDay);
  if (untilLast < 0) return { phase: 'over', idealWeekCents };

  const phase = daysBetween(today, firstDay) > 0 ? 'before' : 'during';
  // before the semester starts, the money still has to last from the first day
  const daysLeft = phase === 'before' ? totalDays : untilLast;
  const paceCents = Math.round(startCents * (daysLeft / totalDays));
  const plan = { phase, idealWeekCents, daysLeft, weeksLeft: daysLeft / 7, paceCents };
  if (cents === null) return plan;
  // under a week to go: all of it can be spent this week
  plan.weekCents = Math.max(0, Math.floor(cents / Math.max(1, daysLeft / 7)));
  plan.aheadCents = cents - paceCents;
  return plan;
}
