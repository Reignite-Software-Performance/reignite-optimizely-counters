import { readFile } from 'node:fs/promises';
import path from 'node:path';
import test from 'node:test';
import assert from 'node:assert/strict';
import { parseSemver, compareSemver, versionFromTag, evaluateRelease, evaluateDrift, checkMetadata, fetchPublishedVersions, flatContainerUrl, REQUIRED_PROPS, checkCopyrightYears, checkPackageIcon, YEAR_CHECKED_FILES } from '../lib.mjs';

const pk = (id, version, xml = '<Project><PropertyGroup><Description>d</Description></PropertyGroup></Project>') => ({ id, version, xml });
const pub = o => new Map(Object.entries(o));

test('semver parse and precedence', () => {
  assert.equal(parseSemver('1.2'), null);
  assert.equal(compareSemver('1.10.0', '1.2.9'), 1);
  assert.equal(compareSemver('1.2.0-beta.1', '1.2.0'), -1);
  assert.equal(compareSemver('1.2.0-beta.2', '1.2.0-beta.10'), -1);
  assert.equal(compareSemver('1.2.0', '1.2.0'), 0);
});

test('tag form', () => {
  assert.equal(versionFromTag('v1.2.0'), '1.2.0');
  assert.equal(versionFromTag('refs/tags/v1.2.3'), '1.2.3');
  assert.equal(versionFromTag('1.2.0'), null);
  assert.equal(versionFromTag('vfoo'), null);
});

test('flat container url is lowercased', () => {
  assert.equal(flatContainerUrl('Reignite.Optimizely.Counters.Core'), 'https://api.nuget.org/v3-flatcontainer/reignite.optimizely.counters.core/index.json');
});

test('release passes when tag equals version and it is new', () => {
  const r = evaluateRelease({ tag: 'v1.2.0', packages: [pk('A', '1.2.0'), pk('B', '1.2.0')], published: pub({ A: ['1.1.1'], B: [] }), minimumMajorMinor: '1.2' });
  assert.deepEqual(r, { ok: true, errors: [], publish: ['A', 'B'] });
});

test('release fails on tag/version mismatch', () => {
  const r = evaluateRelease({ tag: 'v1.2.1', packages: [pk('A', '1.2.0')], published: pub({}), minimumMajorMinor: '1.2' });
  assert.equal(r.ok, false);
});

test('release fails on malformed tag', () => {
  assert.equal(evaluateRelease({ tag: 'release-1', packages: [pk('A', '1.2.0')], published: pub({}), minimumMajorMinor: '1.2' }).ok, false);
});

test('release publishes only the package matching the tag', () => {
  const r = evaluateRelease({ tag: 'v1.3.0', packages: [pk('A', '1.3.0'), pk('B', '1.2.0')], published: pub({ A: ['1.2.0'], B: ['1.2.0'] }), minimumMajorMinor: '1.2' });
  assert.deepEqual(r.publish, ['A']);
  assert.equal(r.ok, true);
});

test('release fails when version already on nuget.org', () => {
  const r = evaluateRelease({ tag: 'v1.2.0', packages: [pk('A', '1.2.0')], published: pub({ A: ['1.2.0'] }), minimumMajorMinor: '1.2' });
  assert.match(r.errors.join(), /already exists/);
});

test('release fails when lower than the highest published', () => {
  const r = evaluateRelease({ tag: 'v1.2.1', packages: [pk('A', '1.2.1')], published: pub({ A: ['1.3.0'] }), minimumMajorMinor: '1.2' });
  assert.match(r.errors.join(), /lower than the highest/);
});

test('release fails below the 1.2 floor', () => {
  const r = evaluateRelease({ tag: 'v1.1.2', packages: [pk('A', '1.1.2')], published: pub({ A: [] }), minimumMajorMinor: '1.2' });
  assert.match(r.errors.join(), /floor/);
});

test('drift: in-sync, ahead, overdue, behind, unpublished', () => {
  const now = new Date('2026-12-28T00:00:00Z');
  const old = new Date('2026-12-01T00:00:00Z'), recent = new Date('2026-12-26T00:00:00Z');
  const run = (version, versions, since) => evaluateDrift({ packages: [pk('A', version)], published: pub({ A: versions }), aheadSince: since, now, thresholdDays: 7 })[0];
  assert.equal(run('1.2.0', ['1.2.0'], old).status, 'in-sync');
  assert.equal(run('1.2.0', ['1.1.1'], recent).status, 'ahead');
  assert.equal(run('1.2.0', ['1.1.1'], old).status, 'overdue');
  assert.equal(run('1.2.0', [], old).status, 'overdue');
  assert.equal(run('1.1.0', ['1.2.0'], old).status, 'behind');
  assert.equal(run('1.2.0', ['1.1.1', '1.3.0-beta.1'], recent).latest, '1.1.1');
});

test('drift threshold is exclusive at exactly N days', () => {
  const now = new Date('2026-12-28T00:00:00Z');
  const r = evaluateDrift({ packages: [pk('A', '1.2.0')], published: pub({ A: ['1.1.1'] }), aheadSince: new Date('2026-12-21T00:00:00Z'), now, thresholdDays: 7 });
  assert.equal(r[0].status, 'ahead');
});

const goodProps = '<Project><PropertyGroup>' + REQUIRED_PROPS.map(k => `<${k}>${k === 'Version' ? '1.2.0' : 'x'}</${k}>`).join('') + '</PropertyGroup></Project>';

test('metadata passes with full props and clean projects', () => {
  assert.deepEqual(checkMetadata({ props: goodProps, packages: [pk('A', '1.2.0')] }), []);
});

test('metadata flags missing props, overrides and non-packable', () => {
  const props = goodProps.replace('<Authors>x</Authors>', '');
  const e = checkMetadata({ props, packages: [pk('A', '1.2.0', '<Project><Authors>me</Authors><IsPackable>false</IsPackable></Project>')] });
  assert.ok(e.some(x => /does not define <Authors>/.test(x)));
  assert.ok(e.some(x => /overrides shared <Authors>/.test(x)));
  assert.ok(e.some(x => /IsPackable=false/.test(x)));
  assert.ok(e.some(x => /Description/.test(x)));
});

test('props commented-out tags do not count', () => {
  const props = goodProps.replace('<Authors>x</Authors>', '<!-- <Authors>x</Authors> -->');
  assert.ok(checkMetadata({ props, packages: [pk('A', '1.2.0')] }).some(x => /<Authors>/.test(x)));
});

test('fetchPublishedVersions: 404 is empty, errors throw', async () => {
  assert.deepEqual(await fetchPublishedVersions('X', async () => ({ status: 404, ok: false })), []);
  assert.deepEqual(await fetchPublishedVersions('X', async () => ({ status: 200, ok: true, json: async () => ({ versions: ['1.0.0'] }) })), ['1.0.0']);
  await assert.rejects(fetchPublishedVersions('X', async () => ({ status: 500, ok: false })));
});

const R = '(c) Reignite Software Performance. All rights reserved.';
test('copyright years: only 2019-2027 passes; upstream attribution is ignored', () => {
  const ok = Object.fromEntries(YEAR_CHECKED_FILES.map(f => [f, `Copyright (c) 2019-2027 Reignite\nCopyright 2010-2020 Upstream Holder`]));
  assert.deepEqual(checkCopyrightYears(ok), []);
  for (const bad of ['Copyright (c) 2019-2026 Reignite', 'Copyright (c) 2025-2027 Reignite', 'Copyright (c) Reignite', 'Copyright (c) 2024-2027 Reignite', 'Copyright (c) 2019-2027, 2028-2029 Reignite']) {
    assert.ok(checkCopyrightYears({ ...ok, LICENSE: bad }).length, bad);
  }
  assert.ok(checkCopyrightYears({ ...ok, NOTICE: null }).some(e => /NOTICE: missing/.test(e)));
});

test('the real LICENSE/NOTICE/README/props carry 2019-2027 and the real icon is wired', async () => {
  const root = path.resolve(import.meta.dirname, '..', '..');
  const files = Object.fromEntries(await Promise.all(YEAR_CHECKED_FILES.map(async f => [f, await readFile(path.join(root, f), 'utf8')])));
  assert.deepEqual(checkCopyrightYears(files), []);
  assert.deepEqual(checkPackageIcon(files['Directory.Build.props'], await readFile(path.join(root, 'packaging', 'icon.png'))), []);
});

test('package icon check flags a missing prop, unpacked icon, missing or non-square file', () => {
  const png = Buffer.alloc(24); png.writeUInt32BE(0x89504e47, 0); png.writeUInt32BE(256, 16); png.writeUInt32BE(256, 20);
  const props = '<Project><PackageIcon>icon.png</PackageIcon><None Include="$(MSBuildThisFileDirectory)packaging/icon.png" Pack="true" PackagePath="\\" /></Project>';
  assert.deepEqual(checkPackageIcon(props, png), []);
  assert.ok(checkPackageIcon(props.replace('<PackageIcon>icon.png</PackageIcon>', ''), png).length);
  assert.ok(checkPackageIcon(props.replace('Pack="true"', ''), png).length);
  assert.ok(checkPackageIcon(props, null).length);
  png.writeUInt32BE(100, 20);
  assert.ok(checkPackageIcon(props, png).length);
});
