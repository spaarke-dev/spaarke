# Task 025 notes: header logo follows the theme (FR-26)

## Changes
- `src/client/webresources/js/sprk_ThemeMenu.js` (CRLF kept; SpaarkeMaster mirror is byte-identical):
  - `LOGO_LIGHT` is now `sprk_SpaarkeBlackFullLogoSVG`; `LOGO_DARK` stays `sprk_spaarkelogoallwhite`; new `LOGO_LIGHT_LEGACY` (`sprk_spaarkefulllogoSVG`, the grey one) and `LOGO_NAME_PATTERN` (all three names, case-insensitive).
  - `updateLogo`: specific selectors are now case-insensitive (`i` flag; the old ones missed `sprk_SpaarkeBlackFullLogoSVG`); the "already correct" and the swap both read the matched Spaarke name instead of `indexOf` on one name; whole body in `try/catch` returning `false`; every `querySelector` goes through `queryOne` (returns null on a throw). Dark still comes from `isDarkUrl` (task 022). It sets only `logoImg.src`: no style, class or attribute change, no element created.
  - The per-attempt "Logo image not found, will retry..." log is gone, so a missing image ends with exactly one `console.log` (after the last of the 10 attempts), as the acceptance criterion says.
  - `initLogo` is unchanged apart from its comment.
  - The helper `queryOne` sits next to `flagEntryKey`, and the doc comment of `updateLogo` avoids the word `themeOption`, because the existing `init` slice test (`between('Spaarke.Theme.init = function', 'Spaarke.Theme.updateLogo = function')`) scans everything between those two markers for URL-building text.
- `themeMenuUrlParity.test.ts`: the logo block is replaced and extended (it asserted the grey logo as the Light result, which FR-26 changes).
- No logo web resource is added or modified.

## Dev checks (read-only GETs on spaarkedev1, 2026-11-30)
- `webresourceset` (`startswith(name,'sprk_') and contains(name,'ogo')`), content decoded:
  - `sprk_SpaarkeBlackFullLogoSVG`: exists, SVG, `fill="black"` only (plus `none`).
  - `sprk_spaarkelogoallwhite`: exists, SVG, `fill="white"` only.
  - `sprk_spaarkefulllogoSVG`: exists, SVG, `fill="#9C9C9C"` (the grey one).
- Header logo configuration: the default theme (`themes`, `isdefaulttheme=true`, "Copy of CRM Default Theme") has `_logoid_value` = `fe63eb72-d173-f011-b4cb-6045bdd6a665` = `sprk_spaarkefulllogoSVG`, so the header logo is one of the three Spaarke names. No escalation trigger fires. The Matter Management app module has no `CustomThemeDefinition` / `OverrideAppHeaderColor` app setting; "Header and navigation refresh" is `2`. The app module's own `webresourceid` is `sprk_spaarkelogoallwhite` (the app icon, not the header logo).
- Not verifiable by API: what the header actually renders (the `<img>` src and the header background). The classic default theme has `navbarbackgroundcolor` `#000000`. If the refreshed header honours it in Light, a black logo would be invisible on it. Task 046 (SC-11) must look at Light on dev; if the header is dark in Light, that is a second escalation trigger (needs a header colour, which ADR-006 2.2 (d) does not allow) and the owner decides.

## Test-scope justifications (beyond the step-5 list)
- Case-insensitive name case (`SPRK_SPAARKEBLACKFULLLOGOSVG`): pins the reason the old selectors missed the black logo.
- `document.querySelector` throwing: pins the "never throws" constraint.
- The table of all three starting logos x dark/light is the step-5 "any of the three names" criterion.

## Left as the POML directs (flag for the reviewer)
- The two specific selectors (`img[src*="spaarkelogo" i]`, `img[src*="sprk_spaarke" i]`) and the generic navbar selectors search the whole top document, not only the header, as before. The generic path builds `<origin>/WebResources/<logo>` for an image with none of the three names. Step 3 says keep them; ADR-006 2.2 (d) says "no other selector targets". Narrowing to the header element is a decision for the owner.

## Deploy list for task 045 (owner go; nothing uploaded here)
- Upload `sprk_ThemeMenu.js` (web resource `sprk_ThemeMenu.js`), then publish. No logo web resource changes: all three already exist on dev with the expected content.

## Main-session review and quality gates (2026-11-30)

- Code review, F1 fixed here (pre-existing): when no Spaarke-named image was found, `updateLogo` fell back to the first navbar image (`[data-id="navbar-container"] img`, `.pa-s img[alt*=logo]`, `.navBarArea img`) and replaced its `src` with a Spaarke logo, so an org logo or user photo in the header could be overwritten. That breaks ADR-006 revision 2.2 (d) (swap only between the Spaarke logos). Now `updateLogo` swaps only an image whose `src` already names one of the three Spaarke logos; anything else is left alone and the call returns false (initLogo keeps retrying while the header loads). The generic selectors and `foundViaSpecific` became dead and are removed. This also settles the agent's open item 2 (selector scope).
- New test: a non-Spaarke header image (`contoso_logo.png`) is never replaced. Parity + blocked-storage suites 60 of 60; mirror byte-identical; mirror ArchTest passes.
- ADR check: clean after the fix (ADR-006 revision 2.2 (d): `src` only, Spaarke logos only).
- Open for task 046 (owner): the dev default theme has `navbarbackgroundcolor` `#000000`; if the refreshed header is dark in Light, the black logo is invisible there and changing the header colour is outside revision 2.2 (d), so it is the owner's decision. Check Light on dev first.

rework: fix-round-1 task 025
