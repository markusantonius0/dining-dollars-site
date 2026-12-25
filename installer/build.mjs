// Builds DiningDollarsSetup.exe with the C# compiler that comes with Windows. Nothing to install.
//   node installer/build.mjs          the installer, in installer/out/
//   node installer/build.mjs --test   the test program instead
import { execFileSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { SCHOOL } from '../src/school.js';

const HERE = path.dirname(fileURLToPath(import.meta.url));
const APP = path.join(HERE, '..');
const OUT = path.join(HERE, 'out');
const NET = 'C:/Windows/Microsoft.NET/Framework64/v4.0.30319';
const test = process.argv.includes('--test');
const { version, clientId } = JSON.parse(fs.readFileSync(path.join(HERE, 'release.json'), 'utf8'));
if (!clientId && !test) console.warn('Warning: release.json has no clientId, so the Connect button cannot work yet.');

fs.mkdirSync(OUT, { recursive: true });
const write = (name, text) => { fs.writeFileSync(path.join(OUT, name), text); return path.join(OUT, name); };

// the app's own files, packed in as they are
const config = JSON.parse(fs.readFileSync(path.join(APP, 'wrangler.jsonc'), 'utf8').replace(/^\s*\/\/.*$/gm, ''));
const files = ['src', 'public'].flatMap(dir => fs.readdirSync(path.join(APP, dir)).sort().map(name => `${dir}/${name}`));
const resources = [
  ...files.map(name => [path.join(APP, name), `app/${name}`]),
  [write('app.json', JSON.stringify({ compatibilityDate: config.compatibility_date, crons: config.triggers.crons, files })), 'app.json'],
  [write('school.json', JSON.stringify(SCHOOL)), 'school.json'],
  [path.join(HERE, 'assets', 'app.ico'), 'app.ico'],
];
const info = write('Info.cs', `using System.Reflection;
[assembly: AssemblyTitle("Dining Dollars Setup")]
[assembly: AssemblyProduct("Dining Dollars")]
[assembly: AssemblyVersion("${version}.0")]
[assembly: AssemblyFileVersion("${version}.0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]
namespace DiningDollars { static class ClientId { public const string Value = ${JSON.stringify(test ? 'test-client' : clientId)}; } }
`);
const sources = fs.readdirSync(path.join(HERE, 'src')).filter(f => f.endsWith('.cs') && !(test && f === 'Program.cs')).map(f => path.join(HERE, 'src', f));
if (test) sources.push(path.join(HERE, 'test', 'Tests.cs'));

const exe = path.join(OUT, test ? 'Tests.exe' : 'DiningDollarsSetup.exe');
const args = ['/nologo', '/optimize+', '/warnaserror+', '/codepage:65001', '/platform:anycpu', `/target:${test ? 'exe' : 'winexe'}`, `/out:${exe}`,
  `/win32icon:${path.join(HERE, 'assets', 'app.ico')}`, `/win32manifest:${path.join(HERE, 'src', 'app.manifest')}`,
  ...['System', 'System.Core', 'System.Drawing', 'System.Windows.Forms', 'System.Net.Http', 'System.Security', 'System.Web.Extensions', ...(test ? ['System.Web'] : [])].map(n => `/reference:${n}.dll`),
  ...resources.map(([file, name]) => `/resource:${file},${name}`), info, ...sources];
try {
  execFileSync(path.join(NET, 'csc.exe'), args.map(a => a.replaceAll('/', a.startsWith('/') ? '/' : '\\')), { stdio: ['ignore', 'pipe', 'inherit'], encoding: 'utf8' });
} catch (err) {
  console.error(err.stdout);
  process.exit(1);
}
console.log(`${path.relative(APP, exe)}  ${(fs.statSync(exe).size / 1024).toFixed(0)} KB`);
