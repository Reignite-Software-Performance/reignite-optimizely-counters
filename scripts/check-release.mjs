// Pre-publish gate: node scripts/check-release.mjs --tag v1.2.0 [--offline]
// Fails unless the tag semver equals the csproj version of the package(s) published, and the
// version is new to (and not lower than anything on) nuget.org. Writes PUBLISH_PACKAGES to
// $GITHUB_ENV when running in Actions.
import { readFile, appendFile } from 'node:fs/promises';
import { readPackages, evaluateRelease, fetchPublishedVersions } from './lib.mjs';

const args = process.argv.slice(2);
const val = n => { const i = args.indexOf(n); return i >= 0 ? args[i + 1] : undefined; };
const tag = val('--tag');
const policy = JSON.parse(await readFile(new URL('./release-policy.json', import.meta.url), 'utf8'));
const { packages } = await readPackages(process.cwd());
const published = new Map();
for (const p of packages) published.set(p.id, await fetchPublishedVersions(p.id));
const r = evaluateRelease({ tag, packages, published, minimumMajorMinor: policy.minimumMajorMinor });
if (!r.ok) { for (const e of r.errors) console.error(`::error::${e}`); process.exit(1); }
console.log(`Release ${tag} OK; publishing: ${r.publish.join(' ')}`);
if (process.env.GITHUB_ENV) await appendFile(process.env.GITHUB_ENV, `PUBLISH_PACKAGES=${r.publish.join(' ')}\n`);
