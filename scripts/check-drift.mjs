// Weekly drift check (Claude-free). Compares main's package versions with nuget.org latest.
// Fails when main has been ahead longer than release-policy.json driftThresholdDays.
// "Ahead since" = commit date of the last change to the <Version> line of Directory.Build.props.
import { readFile } from 'node:fs/promises';
import { execFileSync } from 'node:child_process';
import { readPackages, evaluateDrift, fetchPublishedVersions } from './lib.mjs';

const policy = JSON.parse(await readFile(new URL('./release-policy.json', import.meta.url), 'utf8'));
const { packages } = await readPackages(process.cwd());
const published = new Map();
for (const p of packages) published.set(p.id, await fetchPublishedVersions(p.id));

// `git log` over a shallow clone reports the shallow boundary commit as the one that introduced
// everything, which makes every version look like it landed today and the check pass for the wrong
// reason. Refuse rather than guess; workflows must check out with fetch-depth: 0.
if (execFileSync('git', ['rev-parse', '--is-shallow-repository'], { encoding: 'utf8' }).trim() === 'true') {
  console.error('::error::shallow clone: cannot tell when the version landed. Check out with fetch-depth: 0.');
  process.exit(1);
}

let aheadSince = null;
try {
  const out = execFileSync('git', ['log', '-1', '--format=%cI', '-G<Version>', '--', 'Directory.Build.props'], { encoding: 'utf8' }).trim();
  if (out) aheadSince = new Date(out);
} catch (e) { console.error(`::warning::could not determine when the version landed: ${e.message}`); }

const rows = evaluateDrift({ packages, published, aheadSince, now: new Date(), thresholdDays: policy.driftThresholdDays });
let bad = false;
for (const r of rows) {
  const line = `${r.id}: main ${r.local} vs nuget.org ${r.latest ?? '(unpublished)'} -> ${r.status} (${r.days}d)`;
  if (r.status === 'overdue') { console.error(`::error::${line}; threshold ${policy.driftThresholdDays}d`); bad = true; }
  else if (r.status === 'ahead' || r.status === 'behind') console.log(`::warning::${line}`);
  else console.log(line);
}
process.exit(bad ? 1 : 0);
