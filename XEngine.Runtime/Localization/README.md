# XEngine Localization (`XEngine.Runtime.I18n`)

Engine-level string tables, named parameter formatting, CLDR pluralization, missing-key diagnostics, RTL/BiDi layout (with Arabic contextual shaping), and per-locale font fallback lists shared by gameplay scripts and UI components.

## Mapping to gettext `.po` & XUI `PoCatalog`

`PoStringTableParser.Parse(poText, locale, defaultTableName)` imports standard `.po` files used by Poedit / Weblate / Crowdin and XUI's `PoCatalog`:

| `.po` construct | Engine `StringTable` mapping |
| :--- | :--- |
| `msgctxt "HUD"` | Table name `"HUD"` (empty `msgctxt` uses `defaultTableName`) |
| `msgctxt "HUD:Inventory"` | Table `"HUD"`, key prefix `"Inventory:<msgid>"` |
| `msgid` / `msgstr` | Singular entry key / localized template |
| `msgid_plural` + `msgstr[n]` | Mapped to CLDR plural categories per locale (`zh`/`ja`/`ko`: `other`; `en`/`de`/`fr`/`es`: `one`/`other`; `ru`/`uk`/`pl`: `one`/`few`/`many`/`other`; `ar`: `zero`/`one`/`two`/`few`/`many`/`other`) |
| `#~` obsolete lines | Ignored at runtime |

## Fallback Chain & Missing-Key Tracking

Lookup resolves in order:
1. Exact locale (`zh-TW`)
2. Primary language subtag (`zh`)
3. `Localization.FallbackLocale` (default `en`)
4. Configured `MissingTranslationBehavior`: `ReturnFallback`, `ReturnKey`, or `Throw`

Every miss raises `Localization.MissingKey(locale, table, key)` and is recorded once in `Localization.GetMissingKeys()`.

## Named Parameters, Plurals & Runtime Switching

- Placeholders support both `{name}` and `{{name}}` (optional format specifier `{value:0.0}`) from dictionaries or anonymous objects.
- Call `Localization.SetLocale("zh-CN")` to switch languages at runtime:
  - Updates `UIFontSystem` with that locale's configured fallback font chain (`SetLocaleFontFallbacks`).
  - Fires `Localization.LocaleChanged(oldLocale, newLocale)`.
  - `LocalizedText` components refresh text, `RightToLeft`, horizontal alignment flip, and optional per-locale primary font automatically.

## RTL / BiDi & Per-Locale Font Fallback

- `ThirdParty/Scribe/Scribe/BidiText.cs` performs Arabic contextual presentation-form shaping (`U+0621..U+064A` + Lam-Alef ligatures) and UAX #9-aligned per-line visual reordering (keeping embedded digits and English words left-to-right inside RTL lines, preserving space gaps between reversed words, and mirroring paired brackets).
- `TextComponent.RightToLeft` passes the base direction to Scribe's `TextLayoutSettings` and participates in layout cache keys.
- `Localization.SetLocaleFontFallbacks(locale, fonts)` installs ordered fallback fonts per locale; `UIFontSystem` appends the platform CJK fallback automatically and bumps `AtlasVersion` atomically so mixed-script text resolves missing glyphs immediately.
