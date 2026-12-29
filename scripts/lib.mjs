// Pure, dependency-free helpers shared by the release scripts. No I/O except where a function
// takes an injected reader/fetcher, so the unit tests can drive every branch.
import { readFile, readdir } from 'node:fs/promises';
import path from 'node:path';

const SEMVER = /^(\d+)\.(\d+)\.(\d+)(?:-([0-9A-Za-z.-]+))?(?:\+[0-9A-Za-z.-]+)?$/;

export function parseSemver(text) {
  const m = SEMVER.exec(String(text ?? '').trim());
  if (!m) return null;
  return { major: +m[1], minor: +m[2], patch: +m[3], pre: m[4] ?? null };
}

/** Standard SemVer precedence. A prerelease sorts below its release. Returns -1, 0 or 1. */
export function compareSemver(a, b) {
  const x = typeof a === 'string' ? parseSemver(a) : a;
  const y = typeof b === 'string' ? parseSemver(b) : b;
  if (!x || !y) throw new Error(`cannot compare non-semver values: ${JSON.stringify(a)} ${JSON.stringify(b)}`);
  for (const k of ['major', 'minor', 'patch']) if (x[k] !== y[k]) return x[k] < y[k] ? -1 : 1;
  if (x.pre === y.pre) return 0;
  if (x.pre === null) return 1;
  if (y.pre === null) return -1;
  const xs = x.pre.split('.'), ys = y.pre.split('.');
  for (let i = 0; i < Math.max(xs.length, ys.length); i++) {
    if (xs[i] === undefined) return -1;
    if (ys[i] === undefined) return 1;
    if (xs[i] === ys[i]) continue;
    const xn = /^\d+$/.test(xs[i]), yn = /^\d+$/.test(ys[i]);
    if (xn && yn) return +xs[i] < +ys[i] ? -1 : 1;
    if (xn) return -1;
    if (yn) return 1;
    return xs[i] < ys[i] ? -1 : 1;
  }
  return 0;
}

export function maxSemver(list) {
  return list.length ? list.reduce((a, b) => (compareSemver(a, b) >= 0 ? a : b)) : null;
}

export function xmlTag(xml, tag) {
  const stripped = xml.replace(/<!--[\s\S]*?-->/g, '');
  const m = new RegExp(`<${tag}(?:\\s[^>]*)?>\\s*([^<]*?)\\s*</${tag}>`).exec(stripped);
  return m ? m[1] : null;
}

/** A tag such as v1.2.0 -> '1.2.0'; null when it is not v<semver>. */
export function versionFromTag(tag) {
  const m = /^(?:refs\/tags\/)?v(.+)$/.exec(String(tag ?? ''));
  return m && parseSemver(m[1]) ? m[1] : null;
}

/** nuget.org flat-container URL for a package id (id MUST be lowercased). */
export function flatContainerUrl(id) {
  return `https://api.nuget.org/v3-flatcontainer/${id.toLowerCase()}/index.json`;
}

/** Published versions of an id; [] when the id has never been published (404). */
export async function fetchPublishedVersions(id, fetchImpl = fetch) {
  const res = await fetchImpl(flatContainerUrl(id));
  if (res.status === 404) return [];
  if (!res.ok) throw new Error(`nuget.org returned ${res.status} for ${id}`);
  const body = await res.json();
  return Array.isArray(body.versions) ? body.versions : [];
}

/** Every packable csproj under src/ with its resolved package id and version. */
export async function readPackages(root) {
  const props = await readFile(path.join(root, 'Directory.Build.props'), 'utf8');
  const propsVersion = xmlTag(props, 'Version');
  const out = [];
  const srcDir = path.join(root, 'src');
  for (const d of await readdir(srcDir, { withFileTypes: true })) {
    if (!d.isDirectory()) continue;
    for (const f of await readdir(path.join(srcDir, d.name))) {
      if (!f.endsWith('.csproj')) continue;
      const file = path.join(srcDir, d.name, f);
      const xml = await readFile(file, 'utf8');
      const id = xmlTag(xml, 'PackageId');
      if (!id) continue; // not packable: no PackageId
      out.push({ id, file, version: xmlTag(xml, 'Version') ?? propsVersion, xml });
    }
  }
  return { propsVersion, props, packages: out };
}

/**
 * Pre-publish gate. Returns { ok, errors, publish } where publish is the package ids this tag
 * releases (those whose csproj version equals the tag version).
 * published: Map<id, string[]> of versions already on nuget.org.
 */
export function evaluateRelease({ tag, packages, published, minimumMajorMinor }) {
  const errors = [];
  const tagVersion = versionFromTag(tag);
  if (!tagVersion) return { ok: false, errors: [`tag '${tag}' is not of the form v<semver>`], publish: [] };
  const publish = packages.filter(p => p.version === tagVersion).map(p => p.id);
  if (publish.length === 0) {
    errors.push(`tag ${tag} matches no package version (${packages.map(p => `${p.id}=${p.version}`).join(', ')})`);
  }
  for (const p of packages.filter(p => publish.includes(p.id))) {
    if (!parseSemver(p.version)) { errors.push(`${p.id}: version '${p.version}' is not valid SemVer`); continue; }
    const floor = parseSemver(`${minimumMajorMinor}.0`);
    if (floor && compareSemver(p.version, floor) < 0) errors.push(`${p.id}: ${p.version} is below the ${minimumMajorMinor}.x floor`);
    const have = published.get(p.id) ?? [];
    if (have.includes(p.version)) errors.push(`${p.id}: ${p.version} already exists on nuget.org`);
    const top = maxSemver(have.filter(v => parseSemver(v)));
    if (top && compareSemver(p.version, top) < 0) errors.push(`${p.id}: ${p.version} is lower than the highest published version ${top}`);
  }
  return { ok: errors.length === 0, errors, publish };
}

/**
 * Drift: main is "ahead" for a package when its version is higher than nuget.org's latest (or the
 * package was never published). aheadSince (Date) is when main's current version landed.
 * Returns one row per package: { id, local, latest, status: 'in-sync'|'ahead'|'overdue'|'behind', days }.
 */
export function evaluateDrift({ packages, published, aheadSince, now, thresholdDays }) {
  return packages.map(p => {
    const latest = maxSemver((published.get(p.id) ?? []).filter(v => parseSemver(v) && !parseSemver(v).pre));
    const cmp = latest ? compareSemver(p.version, latest) : 1;
    const days = aheadSince ? Math.floor((now - aheadSince) / 86400000) : 0;
    let status = 'in-sync';
    if (cmp < 0) status = 'behind';
    else if (cmp > 0) status = days > thresholdDays ? 'overdue' : 'ahead';
    return { id: p.id, local: p.version, latest, status, days };
  });
}

/** Required shared metadata: props must define each; csprojs must not override them. */
export const REQUIRED_PROPS = [
  'Authors', 'Company', 'Copyright', 'Version', 'PackageLicenseFile', 'RepositoryUrl', 'RepositoryType',
  'PackageProjectUrl', 'PackageReadmeFile', 'PackageIcon', 'PackageTags', 'IncludeSymbols', 'SymbolPackageFormat',
  'PublishRepositoryUrl', 'EmbedUntrackedSources', 'Deterministic', 'ContinuousIntegrationBuild',
];
export const NOT_OVERRIDABLE = REQUIRED_PROPS.filter(p => p !== 'Version');

export function checkMetadata({ props, packages }) {
  const errors = [];
  for (const k of REQUIRED_PROPS) if (xmlTag(props, k) === null) errors.push(`Directory.Build.props does not define <${k}>`);
  if (!parseSemver(xmlTag(props, 'Version') ?? '')) errors.push('Directory.Build.props <Version> is not valid SemVer');
  for (const p of packages) {
    for (const k of NOT_OVERRIDABLE) {
      if (xmlTag(p.xml, k) !== null) errors.push(`${p.id}: csproj overrides shared <${k}>`);
    }
    if (xmlTag(p.xml, 'IsPackable') === 'false') errors.push(`${p.id}: has a PackageId but IsPackable=false`);
    if (!xmlTag(p.xml, 'Description')) errors.push(`${p.id}: missing <Description>`);
  }
  if (packages.length === 0) errors.push('no packable projects found');
  return errors;
}

/** Licence/copyright year range every Reignite copyright line must carry (Jeff 2026-12-28). */
export const COPYRIGHT_YEARS = '2025-2027';
export const YEAR_CHECKED_FILES = ['LICENSE', 'NOTICE', 'README.md', 'Directory.Build.props'];

/** files: { name: text|null }. Every "Copyright (c) ... Reignite" line must carry exactly COPYRIGHT_YEARS; upstream (Apache) attribution lines never mention Reignite and are not touched. */
export function checkCopyrightYears(files) {
  const errors = [];
  for (const name of YEAR_CHECKED_FILES) {
    const text = files[name];
    if (text == null) { errors.push(`${name}: missing`); continue; }
    const lines = text.split(/\r?\n/).filter((l) => /Copyright \(c\)/i.test(l) && /Reignite/.test(l));
    if (!lines.length) errors.push(`${name}: no "Copyright (c) ${COPYRIGHT_YEARS} Reignite ..." line`);
    for (const l of lines) {
      const ranges = l.match(/\b(?:19|20)\d{2}\s*[-\u2013]\s*(?:19|20)\d{2}\b/g) ?? [];
      if (ranges.length !== 1 || ranges[0] !== COPYRIGHT_YEARS) errors.push(`${name}: copyright year range must be ${COPYRIGHT_YEARS}: ${l.trim()}`);
    }
  }
  return errors;
}

/** Package icon: PackageIcon=icon.png in the shared props, packed at the nupkg root, a square PNG on disk. */
export function checkPackageIcon(propsXml, iconBytes) {
  const errors = [];
  const xml = propsXml.replace(/<!--[\s\S]*?-->/g, '');
  if (!/<PackageIcon>\s*icon\.png\s*<\/PackageIcon>/.test(xml)) errors.push('Directory.Build.props: <PackageIcon>icon.png</PackageIcon> is required');
  if (!/<None\s+Include="[^"]*packaging[\\/]icon\.png"[^>]*Pack="true"[^>]*PackagePath="\\"/.test(xml)) errors.push('Directory.Build.props: packaging/icon.png must be packed at the package root (PackagePath="\\")');
  if (!iconBytes) errors.push('packaging/icon.png is missing');
  else if (iconBytes.length < 24 || iconBytes.readUInt32BE(0) !== 0x89504e47) errors.push('packaging/icon.png is not a PNG');
  else {
    const w = iconBytes.readUInt32BE(16), h = iconBytes.readUInt32BE(20);
    if (w !== h || w < 128 || w > 1024) errors.push(`packaging/icon.png must be square, 128-1024 px (is ${w}x${h})`);
  }
  return errors;
}
