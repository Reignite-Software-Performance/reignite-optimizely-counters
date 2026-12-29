# Changelog

Plain [SemVer](https://semver.org). The source of truth is `<Version>` in `Directory.Build.props`
(a package may override it in its own csproj). Every package is at 1.2.x or higher.

## 1.2.0

- Version scheme: plain SemVer, tags `v<semver>`; the publish workflow refuses a tag that does not
  equal the csproj version, a commit that is not on `main`, or a version that already exists on (or is
  lower than the highest on) nuget.org.
- Weekly drift check comparing `main` with nuget.org (threshold in `scripts/release-policy.json`).
- Shared packaging metadata: symbols (`.snupkg`), SourceLink, deterministic CI builds.
- Core, CMS and Commerce are all 1.2.0.

## 1.1.1, 1.1.0

Published to nuget.org before this scheme existed; no git tags were recorded for them.
