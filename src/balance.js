// Signs in to TouchNet in a Cloudflare browser and reads the balance.
import { SCHOOL } from './school.js';

const SCRIPT_TIMEOUT_MS = 80_000;

export class BalanceError extends Error {
  constructor(code, message) {
    super(message);
    this.code = code;
  }
}

// "$1,234.56" -> 123456, "($1.20)" or "-$1.20" -> -120
export function parseAmount(text) {
  const m = /(\d[\d,]*)\.(\d{2})(?!\d)/.exec(String(text));
  if (!m) return null;
  const cents = Number(m[1].replaceAll(',', '')) * 100 + Number(m[2]);
  return /[-(\u2212]/.test(String(text).slice(0, m.index)) ? -cents : cents;
}

// Runs in Cloudflare's browser service, not in this Worker: it is sent as text, so it can only use
// its arguments. It reports problems as values, never by throwing, so no message can quote the login.
/* node:coverage disable */
async function signInAndRead({ page, browser }, input) {
  const { school, username, password } = input;
  let step = 'open';
  let sentLogin = false;
  try {
    const amount = page.locator('tr')
      .filter({ has: page.locator(`td div[title="${school.account}"]`) })
      .locator('td.text-right').first();
    await page.goto(school.fundsUrl, { waitUntil: 'domcontentloaded', timeout: 25_000 });
    const deadline = Date.now() + 50_000;
    while (Date.now() < deadline) {
      if (await amount.isVisible()) return { ok: true, text: await amount.innerText() };
      if (await page.locator(school.passwordBox).isVisible()) {
        if (sentLogin) {
          const error = page.locator(school.errorText);
          // the page can take a moment to leave after a good login, so only a shown error counts
          if (await error.isVisible() && (await error.innerText()).trim()) return { ok: false, code: 'rejected' };
        } else {
          step = 'sign-in';
          await page.fill(school.usernameBox, username);
          await page.fill(school.passwordBox, password);
          sentLogin = true;
          await page.click(school.signInButton);
          await page.waitForLoadState('domcontentloaded');
        }
      } else if (page.url().startsWith(new URL(school.fundsUrl).origin) && !page.url().startsWith(school.fundsUrl)) {
        // TouchNet lands on its dashboard after sign-in
        step = 'funds';
        await page.waitForLoadState('load');
        await page.goto(school.fundsUrl, { waitUntil: 'domcontentloaded', timeout: 25_000 });
      }
      await page.waitForTimeout(700);
    }
    return { ok: false, code: 'stuck', step, at: page.url().split('?')[0] };
  } catch (err) {
    // the kind of error only: Playwright messages can include what was typed
    const net = /net::[A-Z_]+/.exec(String(err && err.message));
    return { ok: false, code: 'failed', step, sentLogin, kind: net ? net[0] : String(err && err.name) };
  } finally {
    await browser.close().catch(() => {});
  }
}
/* node:coverage enable */

export function buildScript(username, password) {
  const { timeZone, updateHours, ...school } = SCHOOL;
  return `async args => (${signInAndRead})(args, ${JSON.stringify({ school, username, password })})`;
}

async function runOnce(env) {
  let response;
  try {
    response = await env.BROWSER.script(buildScript(env.SCHOOL_USERNAME.trim(), env.SCHOOL_PASSWORD), {
      library: 'playwright', timeout: SCRIPT_TIMEOUT_MS, keepAlive: 10_000,
    });
  } catch {
    return { ok: false, code: 'browser' };
  }
  if (response.status === 429) return { ok: false, code: 'busy' };
  let body = null;
  try { body = await response.json(); } catch { /* handled below */ }
  // Cloudflare's own error text could quote the script, which holds the login: keep only the number
  if (!response.ok || !body?.success || !body.result) return { ok: false, code: 'browser', status: response.status };
  return body.result;
}

const MESSAGES = {
  rejected: 'The school sign-in said the username or password is wrong. Update them in Cloudflare, then tap Refresh.',
  busy: "Cloudflare's free browser is busy or used up for today. Try again in a minute, or tomorrow.",
  stuck: "Signed in, but the balance didn't show up. TouchNet may be down, or the school may want an extra sign-in step.",
  failed: "Couldn't reach TouchNet. Try again in a few minutes.",
  browser: "Cloudflare's browser didn't answer. Try again in a few minutes.",
};

// Returns the balance in cents, or throws a BalanceError whose message is safe to show.
export async function readBalance(env) {
  if (!env.SCHOOL_USERNAME?.trim() || !env.SCHOOL_PASSWORD) {
    throw new BalanceError('no-login', 'Add your school username and password in Cloudflare first.');
  }
  let result = await runOnce(env);
  // TouchNet sometimes drops a connection. Try once more, but never after the login was sent.
  if (!result.ok && result.code === 'failed' && !result.sentLogin) result = await runOnce(env);
  if (!result.ok) {
    const { code, step, kind, at, status } = result;
    console.error(JSON.stringify({ event: 'balance_failed', code, step, kind, at, status }));
    throw new BalanceError(code, MESSAGES[code] ?? MESSAGES.browser);
  }
  const cents = parseAmount(result.text);
  if (cents === null) throw new BalanceError('unreadable', "TouchNet's page has changed and the balance couldn't be read.");
  return cents;
}
