---
title: CI/CD
parent: Reference
nav_order: 5
description: "GitHub Actions workflows: continuous integration, releases, GitHub Pages and wiki."
---

# CI/CD

All automation lives in `.github/workflows`. Three workflows keep the project healthy and
publish its artifacts and documentation.

## Continuous integration - `ci.yml`

| Property | Value |
|:---------|:------|
| Triggers | Push to `master`, pull requests, manual dispatch |
| Runners | `windows-latest`, `ubuntu-latest`, `macos-latest` |
| Steps | Restore, build (Release), test, upload test results and coverage on each OS |
| Inspection | A separate `inspectcode` job runs `jb inspectcode` on `windows-latest` and fails on any finding |

The build matrix runs on all three desktop platforms, so platform-specific code is compiled and
tested everywhere. The build runs the Meziantou and Roslynator analyzers and is expected to stay
warning-free, so a green CI run means zero compiler and analyzer warnings. The `inspectcode` job
adds the JetBrains inspection gate: the run must report zero findings. Every workflow installs the
.NET 11 SDK explicitly (`dotnet-version: 11.0.100`) so runners do not depend on a preinstalled SDK.

> **C# language level**
>
> The solution targets C# 15 (`.NET 11`), but the JetBrains command-line tools do not recognize
> that language level yet and abort analysis with `Unexpected C# version CSharp15`. CI therefore
> passes `--properties:LangVersion=14`; the code contains no C# 15-only syntax. Remove the
> override from `ci.yml` and the contributor instructions once InspectCode supports C# 15.

Test results (`*.trx`) and coverage output are uploaded as per-platform artifacts
(`test-results-<os>` and `code-coverage-<os>`).

## Release - `release.yml`

| Property | Value |
|:---------|:------|
| Triggers | Push of a `release_*` or `v*` tag, or manual dispatch with a tag input |
| Runners | `windows-latest` (verify), plus one package job per target platform |
| Permissions | `contents: write` |

Flow:

1. **verify** - builds and runs the full test suite on `windows-latest`.
2. **package** - publishes single-file, framework-dependent builds (`--self-contained false`,
   `-p:PublishSingleFile=true`, `-p:IncludeNativeLibrariesForSelfExtract=true`) for six runtime
   identifiers and creates:

   | Platform | Runtime identifiers | Bundle |
   |:---------|:--------------------|:-------|
   | Windows | `win-x64`, `win-arm64` | `release_<version>_<rid>.zip` |
   | Linux | `linux-x64`, `linux-arm64` | `release_<version>_<rid>.tar.gz` |
   | macOS | `osx-x64`, `osx-arm64` | `release_<version>_<rid>.dmg` |

   A `.sha256` checksum file is created for every bundle. Windows zips contain the single-file
   `RomValidator.exe` plus `7za.exe` and `7za_arm64.exe`. Linux archives contain the single-file
   executable, marked executable before packaging. macOS disk images contain
   `ROM Validator.app` with an ad-hoc signature and app icon. Every bundle also includes
   `LICENSE.txt`, `ReadMe.md` and `WhatsNew.md`; debug symbols and XML documentation are excluded.
3. **appimage** - publishes self-contained Linux builds and creates
   `release_<version>_linux-x64.AppImage` and `release_<version>_linux-arm64.AppImage` with
   `appimagetool`. The x64 image is built on `ubuntu-latest`; the ARM64 image is built natively on
   `ubuntu-24.04-arm`. Each AppImage contains a `.desktop` entry, the application icon and the
   license/readme/what's-new files.
4. **installer** - publishes self-contained Windows builds and compiles Inno Setup installers with
   `ISCC.exe` (preinstalled on the Windows runner):
   `release_<version>_win-x64.Setup.exe` and `release_<version>_win-arm64.Setup.exe`. The setup
   programs include the .NET runtime, create Start Menu and optional desktop shortcuts, and
   register an uninstaller.
5. **release** - checks out the repository history, then creates a GitHub release for the tag and
   attaches all bundles, installers, AppImages and checksums, with automatically generated release
   notes.

### Creating a release

```powershell
git tag release_3.0.4
git push origin release_3.0.4
```

The version in the bundle names comes from the tag (`release_` or a leading `v` is stripped). This
naming convention is compatible with the in-app update check, which parses tags such as
`release_3.0.4` and `v3.0.4`. Keep the tag in sync with `AssemblyVersion` / `FileVersion` in
`RomValidator.csproj`.

A manual dispatch of the workflow with the tag input can be used to re-publish an existing tag.

## Documentation - `docs.yml`

| Property | Value |
|:---------|:------|
| Triggers | Push to `master` that changes `docs/**` or the workflow itself, manual dispatch |
| Permissions | `contents: write`, `pages: write`, `id-token: write` |

### GitHub Pages

The `pages` job builds this documentation with Jekyll (using the
[just-the-docs](https://just-the-docs.github.io/just-the-docs/) theme) and deploys it with the
official GitHub Pages actions:

1. `actions/configure-pages` - enables Pages with the "GitHub Actions" source when needed.
2. `actions/jekyll-build-pages` - builds `docs/` into `_site/`.
3. `actions/upload-pages-artifact` + `actions/deploy-pages` - publishes the site.

The site is available at <https://purelogiccode.github.io/RomValidator/>.

> **One-time setup**
>
> If the Pages site has never been enabled, open **Settings > Pages** and select
> **GitHub Actions** as the source, or let `configure-pages` enable it on the first run.

### GitHub Wiki

The `wiki` job runs `.github/scripts/publish-wiki.sh`, which:

1. clones `<repository>.wiki.git`,
2. strips YAML front matter from every `docs/*.md` page and copies the content to the wiki
   (`index.md` becomes `Home.md`),
3. generates `_Sidebar.md` from the page titles and sections,
4. commits and pushes only when something changed.

The wiki clone and push require a token that is allowed to write to the wiki repository. Create a
repository secret named **`WIKI_TOKEN`** (classic personal access token with the `repo` scope) to
guarantee this. If the secret is absent, the workflow falls back to `GITHUB_TOKEN`; on
repositories where `GITHUB_TOKEN` cannot push to the wiki the job emits a warning and skips the
sync instead of failing.

> **First wiki page**
>
> A wiki repository does not exist until the first page has been created in the GitHub UI. Open
> the **Wiki** tab once and save a page, then run the workflow again.

## Related pages

- [Build from Source](build-from-source)
- [Contributing](contributing)
