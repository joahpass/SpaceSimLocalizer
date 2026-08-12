# Changelog

## 1.3.0-beta.3

- Connected the seven remaining solver and history option labels through two
  fingerprint-verified UI-only runtime lookup wrappers.
- Preserved every original English enum array, selection index, and `.sim`
  storage value while translating both combo previews and selectable items.
- Added display-alias schema v3 with exact call RVA, original target,
  instruction fingerprint, argument register, return RVA, and source allowlist.
- Completed independent `deepseek-v4-flash` analysis and three-vote terminology
  review; all seven fixed Simplified Chinese terms passed 3:0.
- Hardened release packaging so a running older launcher cannot corrupt or
  partially overwrite the versioned build output.

## 1.3.0-beta.2

- Replaced player-facing percentages and review-stage labels with the three
  concrete states: localized, not localized, and incompatible.
- Added a real `deepseek-v4-flash` maintainer pool for parallel wording
  proposals, independent multi-vote review, and consensus-only application.
- Accepted 35 consensus-polished Simplified Chinese strings and regenerated the
  Noto Sans SC subset for every character used by the resulting language pack.
- Catalog-only runtime aliases now remain explicitly untranslated until a
  verified UI call site is patched; stored enum and `.sim` values stay English.

## 1.3.0-beta.1

- Added per-string UI records and screenshot OCR/sidecar auditing.
- Added schema v2 display aliases with approved reference fingerprints; aliases
  without verified UI call sites remain explicitly disconnected.
- Added diagnostic export without game binaries, resources, credentials or
  personal identifiers.
- Stable release builds fail when visible text, aliases, or font coverage are
  incomplete; prerelease builds retain the unresolved list.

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
