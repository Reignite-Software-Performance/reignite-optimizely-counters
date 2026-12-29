// Fails when Directory.Build.props lacks the shared packaging metadata or a packable project
// overrides it. node scripts/check-metadata.mjs
import { readPackages, checkMetadata } from './lib.mjs';
const { props, packages } = await readPackages(process.cwd());
const errors = checkMetadata({ props, packages });
if (errors.length) { for (const e of errors) console.error(`::error::${e}`); process.exit(1); }
console.log(`Packaging metadata OK for ${packages.length} packable project(s).`);
