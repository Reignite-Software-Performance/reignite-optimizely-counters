# Changelog

Plain [SemVer](https://semver.org). The source of truth is `<Version>` in `Directory.Build.props`
(a package may override it in its own csproj). Every package is at 1.2.x or higher.

## Unreleased

- DXP telemetry: the tests consume `Reignite.Profiler.Telemetry` (renamed from `Reignite.Profiler.IncidentTelemetry`)
  `1.2.0-dev.1` from the Reignite private NuGet feed (temporary; see `Directory.Build.props`). Config section
  `Performance:Agent:IncidentTelemetry:*` is unchanged. The `DXP_LOCAL_NUGET` local-folder restore is gone.

## 1.2.0

- Version scheme: plain SemVer, tags `v<semver>`; the publish workflow refuses a tag that does not
  equal the csproj version, a commit that is not on `main`, or a version that already exists on (or is
  lower than the highest on) nuget.org.
- Weekly drift check comparing `main` with nuget.org (threshold in `scripts/release-policy.json`).
- Shared packaging metadata: symbols (`.snupkg`), SourceLink, deterministic CI builds.
- Core, CMS and Commerce are all 1.2.0.

## 1.1.1, 1.1.0

Published to nuget.org before this scheme existed; no git tags were recorded for them.
