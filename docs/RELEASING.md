# Tests, builds and releases

`VERSION` supplies the package, tool and extension version. Update both extension manifests and `extensions/chatgpt-auth/package.json` in the same version checkpoint. Keep the upstream OpenAI assembly version intact for binary compatibility.

1. [Tests](../.github/workflows/tests.yml) checks the release commit on pushes, then runs the SDK, native integration, workflow and extension suites across Linux, Windows, Intel macOS and Apple Silicon macOS. Pull requests only run tests.
2. [Build](../.github/workflows/build.yml) runs after the test matrix succeeds for a push or manual dispatch. The reusable job uses read-only permissions, builds portable assets, runs the native example and README demo offline, checks the README download links against the release files, verifies archive contents, compiles the extracted QuickStart and runs clean .NET 8 consumers for each NuGet package. It also lints the Firefox extension.
3. [Release](../.github/workflows/release.yml) accepts only successful same-repository default-branch pushes or manual runs. It verifies the originating workflow, branch, commit, version and artifacts. The publisher checks out no triggering code and executes no downloaded artifact. It reads the version and release notes as data.

## Local rehearsal

Start with a clean checkout. Previously generated JSON files under the proxy project's `bin` or `artifacts` folders can enter a later local publish when switching build roots. Check for nested build folders in the archive. The published 2.0.0 proxy was built on a clean hosted runner and contains no such folders.

```powershell
./build.ps1 -BuildRoot artifacts/build
./tools/Publish-Release.ps1 -ValidateOnly
node tools/ci/check-commit.cjs HEAD 2.0.0
```

The release folder contains the three NuGet packages, managed DLL ZIP, .NET 10 proxy ZIP, Chromium ZIP, Firefox ZIP, unsigned Firefox XPI and `SHA256SUMS.txt` covering the eight binary assets. The native default requires no browser. The SDK and proxy archives include `BROWSER.md` for optional interactive modes. The Linux test job runs real Chromium against a loopback fixture before building. Browser executables and profiles are excluded. Only CI uses `-SkipTests` after the upstream tests have passed. Keep `-ValidateOnly` for local validation.

## Publish

- Update [release notes](RELEASE_NOTES.md), the [changelog](../CHANGELOG.md) and [migration guide](MIGRATION.md). Explain any planned versions folded into this release.
- Use the commit conventions in [CONTRIBUTING.md](../CONTRIBUTING.md). End with `chore(release): X.Y.Z`. Test the exact revision and review all checksums before authorizing a push to the default branch.
- The release title is `vX.Y.Z`. The publisher includes a short categorized summary, a note about any unpublished version checkpoints and a collapsed list of linked commits. Existing tags are never moved to a different commit.
- After editing `tools/ci/release.cjs` or `tools/ci/monitor-issue.cjs`, run `node tools/ci/sync-workflows.mjs` and rerun tests. These scripts are embedded in the privileged workflows and a test checks that the copies agree.
- Verify the run, tag, checksums and downloadable files on GitHub. Local verification and hosted publication are separate steps.
- For a follow-up that only records results for a published version, include the version and `[skip release]` in the tip commit message. For example, use `docs(release): record 2.0.0 platform results [skip release]`. Tests and packaging still run. Only the publishing job skips that commit, so the original tag and binaries stay in place.
