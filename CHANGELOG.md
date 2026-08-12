# Changelog

## 1.3.0-beta.1

- Added per-string UI review records, screenshot OCR/sidecar auditing and honest
  translation, in-game review, native review and font-coverage metrics.
- Added schema v2 display aliases with approved reference fingerprints; aliases
  without verified UI call sites remain explicitly disconnected.
- Added diagnostic export without game binaries, resources, credentials or
  personal identifiers.
- Stable release builds now fail when translation, in-game review or font
  coverage is incomplete; prerelease builds retain the unresolved report.

## 1.2.0

- Added Japanese (`ja-JP`) and French (`fr-FR`) preview language packs generated
  from the same reviewed UI-only reference set as the Chinese stable pack.
- Added target-specific Noto font subsets with complete glyph validation.
- Added reusable locale-preparation and glyph-export CLI commands.
- Release builds now publish the GUI EXE, CLI EXE, and every language pack as
  individual GitHub assets in addition to the all-in-one ZIP.

## 1.1.1

- Replaced the generic boxed Chinese-character logo with a restrained text mark.
- Added a persistent Chinese/English launcher-language switch.
- Moved static and runtime UI copy into matching localization dictionaries so
  additional launcher languages can be added without redesigning the window.

## 1.1.0

- Redesigned the WPF launcher as a compact desktop utility inspired by
  `astrbot_plugin_lifelike_companion`.
- Added dedicated overview, language, and diagnostics workspaces with restrained
  window, page-transition, status, and button motion.
- Added concise game, language-pack, and pristine-backup status indicators.
- Kept language packs synchronized across the overview and language workspaces.
- Moved external packs and recovery tooling into clearer maintenance surfaces.

## 1.0.0

- Added one-click Chinese UI with automatic Steam library discovery.
- Added schema v2 language packs with exact RIP/absolute reference fingerprints.
- Added 53 mixed-reference UI translations without modifying internal consumers.
- Bundled CJK font replacement and full translated glyph coverage.
- Added safe backup, verification, restore, release checksums and update prompts.
