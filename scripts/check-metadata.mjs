// Fails when Directory.Build.props lacks the shared packaging metadata (incl. the package icon), a packable
// project overrides it, or a Reignite copyright line is not 2025-2027. node scripts/check-metadata.mjs
import { readFile } from 'node:fs/promises';
import { join } from 'node:path';
import { readPackages, checkMetadata, checkCopyrightYears, checkPackageIcon, YEAR_CHECKED_FILES } from './lib.mjs';
const root = process.cwd();
const { props, packages } = await readPackages(root);
const read = (f, enc) => readFile(join(root, f), enc).catch(() => null);
const files = Object.fromEntries(await Promise.all(YEAR_CHECKED_FILES.map(async (f) => [f, await read(f, 'utf8')])));
const errors = [
  ...checkMetadata({ props, packages }),
  ...checkCopyrightYears(files),
  ...checkPackageIcon(props, await read('packaging/icon.png')),
];
if (errors.length) { for (const e of errors) console.error(`::error::${e}`); process.exit(1); }
console.log(`Packaging metadata OK for ${packages.length} packable project(s).`);
