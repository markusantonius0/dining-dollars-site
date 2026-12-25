// The hidden browser against a pretend TouchNet and school sign-in page, with the same boxes and redirects as the real ones.
import assert from 'node:assert/strict';
import { execFile } from 'node:child_process';
import fs from 'node:fs';
import http from 'node:http';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const EXE = path.join(path.dirname(fileURLToPath(import.meta.url)), '..', 'out', 'Tests.exe');
const PASSWORD = 'p"a\'s\\s <b> é $1';
const posts = [];
let drops = 0;
const server = http.createServer(async (req, res) => {
  const url = new URL(req.url, 'http://x');
  const inside = /in=yes/.test(req.headers.cookie ?? '');
  const html = body => { res.setHeader('Content-Type', 'text/html; charset=utf-8'); res.end('<!DOCTYPE html>' + body); };
  const form = error => html(`<form method="post" action="/adfs/ls"><input id="userNameInput" name="u"><input id="passwordInput" name="p" type="password"><span id="submitButton" onclick="document.forms[0].submit()">Sign in</span></form><div id="error"><span id="errorText">${error}</span></div>`);
  if (drops > 0 && url.pathname === '/web/Deposit') { drops -= 1; req.socket.destroy(); return; }
  if (url.pathname === '/web/Deposit') {
    if (!inside) { res.writeHead(302, { Location: '/adfs/ls' }); res.end(); return; }
    // the real page fills in its table a moment after it loads
    html(`<table id="t"></table><script>setTimeout(() => { t.innerHTML = '<tr><td><div title="OTHER">x</div></td><td class="text-right">$9.99</td></tr><tr><td><div title="DININGDOLLARS">Dining</div></td><td class="text-right"> $84.33 </td></tr>'; }, 700)</script>`);
  } else if (url.pathname === '/adfs/ls' && req.method === 'POST') {
    let body = ''; for await (const part of req) body += part;
    const sent = new URLSearchParams(body); posts.push([sent.get('u'), sent.get('p')]);
    if (sent.get('p') !== PASSWORD) { form('Incorrect user ID or password.'); return; }
    res.writeHead(302, { 'Set-Cookie': 'in=yes; Path=/', Location: '/web/' }); res.end();
  } else if (url.pathname === '/adfs/ls') form('');
  else html('<h1>Dashboard</h1>');
});
await new Promise(done => server.listen(0, '127.0.0.1', done));
const fundsUrl = `http://127.0.0.1:${server.address().port}/web/Deposit`;
const read = (password, change = { fundsUrl }) => new Promise((done, fail) => execFile(EXE, ['--browser', JSON.stringify(change), ' sam@example.edu ', password], { timeout: 80_000 }, (err, out) => (err ? fail(err) : done(out.trim()))));
const leftovers = () => fs.readdirSync(os.tmpdir()).filter(f => f.startsWith('DiningDollars-'));

try {
  const before = leftovers().length;
  const good = await read(PASSWORD);
  assert.match(good, /^8433 in/);
  assert.deepEqual(posts, [['sam@example.edu', PASSWORD]]);
  assert.match(await read('wrong'), /^rejected in/);
  assert.equal(posts.length, 2, 'a wrong password is sent once');
  drops = 1;
  assert.match(await read(PASSWORD), /^8433 in/);
  drops = 999;
  assert.match(await read(PASSWORD), /^failed in/);
  assert.equal(leftovers().length, before, 'throwaway profiles are removed');
  console.log(`hidden browser: right, wrong, dropped and down all handled (${good})`);
} finally { server.close(); }
