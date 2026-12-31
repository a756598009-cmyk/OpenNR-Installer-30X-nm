# Releasing OpenNR Installer China (1.0.7+)

This fork uses GitHub Releases for **version metadata and release notes only**. The installer EXE is distributed through
the fixed Quark share. The app never downloads an EXE from GitHub, verifies an updater signature, replaces its running
executable, or restarts itself.

## App update channel

On every launch, the app requests:

`https://api.github.com/repos/a756598009-cmyk/OpenNR-Installer-30X-nm/releases/latest`

It tries four sources in order: GH-Proxy, GHFast, GHProxy.net, then the official GitHub API. Each source has an 8-second
per-request timeout. HTTP errors (including 404/403/429), timeouts, HTML/error pages, malformed JSON, and metadata that does
not identify this exact repository are skipped. The first valid latest-release record is used. It compares `tag_name`
(for example, `v1.0.7`) with the version compiled into the app. The endpoint represents the latest published,
non-draft, non-prerelease release. A matching or older version means **Up to date** and does not show the update banner.
A newer version shows the release body as the update notes.

Metadata source order:
1. `https://gh-proxy.com/https://api.github.com/repos/a756598009-cmyk/OpenNR-Installer-30X-nm/releases/latest`
2. `https://ghfast.top/https://api.github.com/repos/a756598009-cmyk/OpenNR-Installer-30X-nm/releases/latest`
3. `https://ghproxy.net/https://api.github.com/repos/a756598009-cmyk/OpenNR-Installer-30X-nm/releases/latest`
4. `https://api.github.com/repos/a756598009-cmyk/OpenNR-Installer-30X-nm/releases/latest`

- **Download** in the startup banner opens `https://pan.quark.cn/s/96256170ed6d?pwd=PTcf`.
- **Not now** only dismisses the banner; it does not open a browser.
- **Settings -> Update** runs the same version check and opens the same Quark link when a newer version is available.

A GitHub app release therefore needs a public tag and release-notes body. It does not need an EXE asset, `SHA256SUMS.txt`,
`SHA256SUMS.txt.sig`, or an updater private key. The fixed Quark link must point to the actual installer build you want
people to download. Keep it current when publishing a new EXE.

### First move from upstream 1.0.6

An already-installed upstream 1.0.6 still checks the original upstream repository. It cannot discover this fork's new update
channel. Those users must download and run this fork's 1.0.7 once from the Quark page. Version 1.0.7 migrates only the
known old default App repository setting in an existing `config.json`; custom App repositories and the independent Addon
and Payload repositories are preserved. From then on, update checks use this fork.

## Publishing an installer update

1. Set `<Version>` in `src/AmdNr.App/AmdNr.App.csproj` and the assembly version in `src/AmdNr.App/app.manifest` to the
   same version, for example `1.0.7` and `1.0.7.0`.
2. Build the single-file Windows executable using the project's normal publish command:

   ```powershell
   dotnet publish src\AmdNr.App\AmdNr.App.csproj -c Release -r win-x64 -o artifacts\publish\win-x64 -nologo -v q
   ```

3. Upload `artifacts\publish\win-x64\OpenNR-Installer.exe` to the Quark share configured in
   `src/AmdNr.App/Services/AppUpdate.cs` (`DownloadUrl`).
4. Publish a **public, non-draft, non-prerelease** GitHub Release in `a756598009-cmyk/OpenNR-Installer-30X-nm`, with tag
   `v<version>` and the release notes in its body. No binary assets or signatures are needed by the update checker.
5. Run `tools\check-release.ps1`. It checks that the project version, latest public GitHub release tag and Quark destination
   agree. Do not announce the update if the latest tag is missing or does not match.

GitHub's latest-release endpoint excludes drafts and prereleases. A draft, prerelease, private repository, missing release,
or malformed version tag will not produce a usable update notice. The first three sources are third-party public proxies;
they can be unavailable or rate-limited, so the app validates every response and falls through to the next source.

## Payload integrity is separate

This simplified updater changes **only installer distribution**. The installer's payload download and installation integrity
checks remain in place: component files continue to be checked against the size and SHA-256 values in `payload.json` and
release manifests. Do not remove or weaken those checks as part of this update-channel change.

`payload.json` says which files exist, where they are, and what they must be. `payload/README.md` explains its fields. For
each file, `url` is the address, `mirrors` are fallback addresses, `size` is the byte count, and `sha256` is the expected
hash. Never change bytes under an old component version number; publish changed bytes under a new version and address.

Publish payload files before the manifest that names them. Keep `payload.json` and `api-db.json` in the intended resource
locations, and verify the published files with the existing `tools\publish-payload.ps1` workflow. Payload source URLs,
Addon release repositories and the installer update repository are separate settings; changing the installer update repo
must not rewrite the Addon or Payload configuration.