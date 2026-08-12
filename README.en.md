# SpaceSim Localizer

[简体中文](README.md) · [English](README.en.md) · [Latest release](https://github.com/joahpass/SpaceSimLocalizer/releases/latest) · [Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3781167033)

![SpaceSim Localizer](assets/branding/spacesim-localizer-cover.png)

An open-source, reversible localization launcher for Steam App `4055380`.
The current release is verified against SpaceSim Build `24640309`.

The Workshop page is the subscription and update entry. The executable and
language packs remain available from GitHub Releases.

## Download

For the easiest setup, download
[`SpaceSimLocalizer-win-x64.zip`](https://github.com/joahpass/SpaceSimLocalizer/releases/latest/download/SpaceSimLocalizer-win-x64.zip).
It contains the launcher, CLI, and every available language pack.

Individual downloads:

- [`SpaceSimLocalizer.exe`](https://github.com/joahpass/SpaceSimLocalizer/releases/latest/download/SpaceSimLocalizer.exe)
- [`SpaceSim-zh-CN.sslpack`](https://github.com/joahpass/SpaceSimLocalizer/releases/latest/download/SpaceSim-zh-CN.sslpack)
- [`SpaceSim-ja-JP.sslpack`](https://github.com/joahpass/SpaceSimLocalizer/releases/latest/download/SpaceSim-ja-JP.sslpack)
- [`SpaceSim-fr-FR.sslpack`](https://github.com/joahpass/SpaceSimLocalizer/releases/latest/download/SpaceSim-fr-FR.sslpack)
- [`SHA256SUMS.txt`](https://github.com/joahpass/SpaceSimLocalizer/releases/latest/download/SHA256SUMS.txt)

Place `SpaceSimLocalizer.exe` and the desired `.sslpack` files in the same
folder. Run the launcher, select a language, and use the primary action.
The launcher automatically discovers the game in all configured Steam
libraries. No .NET installation is required.

## Language packs

| Locale | Display name | Channel |
| --- | --- | --- |
| `zh-CN` | 简体中文 | Stable |
| `ja-JP` | 日本語 | Preview |
| `fr-FR` | Français | Preview |

Native-speaker terminology and tone improvements for the preview packs are
welcome.

The launcher itself can switch between English and Simplified Chinese from the
top-right button. Language selectors show names only, and game status is always
shown as “Localized,” “Not localized,” or “Incompatible.” The language choice is
remembered for the current Windows user.

## Safety model

- Every language switch is rebuilt from a SHA-256-verified pristine backup.
- EXE translations are written to a separate `.l10n` section.
- Schema v2 packs redirect only the exact instruction or data references listed
  in their reviewed `exe-refs.json`.
- Unknown builds, changed reference fingerprints, running game processes,
  locked files, and failed validation stop the operation before replacement.
- Original files can be restored at any time.
- Backups are stored under
  `%LOCALAPPDATA%\SpaceSimLocalizer\backups`.

The project is currently unsigned. Windows SmartScreen may show a reputation
warning on first launch; compare downloads with `SHA256SUMS.txt`.

## Translation boundaries

Each `translation-methods.json` identifies how a string is handled:

- `asset-whole-text`: complete visible text files such as descriptions;
- `asset-visible-json`: explicitly visible fields in `.sim` JSON;
- `exe-source-ui-only`: source strings confirmed to be UI-only;
- `exe-reference-scoped`: only reviewed UI references are redirected;
- `runtime-display-alias`: translated display text with the original storage
  value preserved;
- `internal-unsupported`: protocols, scripts, enum IDs, and internal errors that
  must remain unchanged.

This separation prevents translated labels from changing save values, scripts,
network data, or internal library behavior.

Schema v3 runtime aliases replace only the preview and item-label pointers
passed to the verified combo-box helpers. The original English enum arrays,
selection indices, and `.sim` values remain byte-for-byte unchanged.

## CLI

The standalone CLI provides equivalent maintenance commands:

```text
scan
export-po
prepare-locale
export-glyphs
build-pack
apply
verify
restore
```

Run `SpaceSimLocalizer.Cli.exe --help` for arguments.

## Build from source

.NET 8 SDK is required:

```powershell
dotnet run --project tests\SpaceSimLocalizer.Tests -c Release
.\scripts\build-release.ps1
```

The release script produces standalone GUI and CLI executables, three
independent language packs, the all-in-one ZIP, Workshop materials, and a
SHA-256 manifest.

Quality and safety validation data remains available to maintainers through the
CLI and is not shown in the player launcher. Maintainers use
`.\scripts\build-release.ps1 -Prerelease` for test artifacts.

Maintainers can use parallel `deepseek-v4-flash` proposal jobs followed by
independent consensus votes. Only entries that pass consensus, placeholder,
format, and font checks are written to the release catalog. See
[`CONTRIBUTING.md`](CONTRIBUTING.md); API keys remain in Windows Credential
Manager.

## Reporting issues

Please include the tool version, SpaceSim Build ID, the affected screen, and
`scan` or `verify` output. Remove usernames and private paths. Never upload game
executables, `assets.data`, API keys, Steam credentials, or memory dumps.

SpaceSim Localizer is unofficial and is not affiliated with the SpaceSim
developer, Valve, or Steam.

## License

Source code is licensed under MIT. Fonts and third-party components retain
their original licenses; see
[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
