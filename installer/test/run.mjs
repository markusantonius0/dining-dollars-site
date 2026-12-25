// Builds the tests and runs them in three parts at once, at 100% and then at 150% screen scaling. Pictures of every screen land in installer/out/screens.
import { execFile, execFileSync } from 'node:child_process';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const INSTALLER = path.join(path.dirname(fileURLToPath(import.meta.url)), '..');
execFileSync(process.execPath, [path.join(INSTALLER, 'build.mjs'), '--test'], { stdio: 'inherit' });
await import('./same-numbers.mjs');
for (const zoom of ['1', '1.5']) {
  console.log(`\n${zoom * 100}%`);
  await Promise.all([0, 1, 2].map(part => new Promise(done => {
    execFile(path.join(INSTALLER, 'out', 'Tests.exe'), [path.join(INSTALLER, 'out', `screens-${zoom * 100}`), String(part), '3', zoom], { timeout: 40_000 },
      (err, out) => { console.log(out.trim()); if (err) process.exitCode = 1; done(); });
  })));
}
