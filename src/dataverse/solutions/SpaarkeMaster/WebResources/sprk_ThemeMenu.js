/**
 * Theme Menu Command Bar Handler
 *
 * MINIMAL web resource per ADR-006.
 * Only handles ribbon invocation; actual logic in shared library.
 *
 * The URL routine (Spaarke.Theme.buildThemeUrl) is a hand-synced ES5 copy of buildMdaThemeUrl in
 * src/client/shared/Spaarke.UI.Components/src/utils/themeStorage.ts, which is the original: a plain web
 * resource cannot import it. src/__tests__/themeMenuUrlParity.test.ts runs one case table through both and
 * fails when they differ. Change both together.
 *
 * @see ADR-006 - Prefer PCF over web resources (revision 2.2: the theme-menu allowance)
 * @see projects/mda-darkmode-theme/spec.md Section 3.3
 */

var Spaarke = window.Spaarke || {};
Spaarke.Theme = Spaarke.Theme || {};

(function() {
    'use strict';

    var STORAGE_KEY = 'spaarke-theme';
    // Local change stamp (epoch ms); same key as themeStorage.ts (spec FR-11)
    var CHANGED_AT_KEY = 'spaarke-theme-changed-at';
    // The shell reload waits at most this long for the Dataverse write (spec NFR-02)
    var PERSIST_TIMEOUT_MS = 2000;
    // Light or Dark only (spec FR-09). Any other value, including a legacy 'auto', means light.
    var VALID_THEMES = ['light', 'dark'];

    // The shell's theme entry inside the 'flags' URL parameter: flags=themeOption=darkmode
    var THEME_OPTION_KEY = 'themeOption';
    var THEME_OPTION_DARK_ENTRY = 'themeOption=darkmode';

    // Logo web resource names (without publisher prefix path)
    var LOGO_LIGHT = 'sprk_spaarkefulllogoSVG';    // Default colored logo for light mode
    var LOGO_DARK = 'sprk_spaarkelogoallwhite';    // White logo for dark mode

    /** The key of a flags entry: the text before its first '='. */
    function flagEntryKey(entry) {
        var at = entry.indexOf('=');
        return at === -1 ? entry : entry.slice(0, at);
    }

    /**
     * Split a URL into its path, raw query segments and fragment, and list the entries of every 'flags'
     * parameter (a comma-separated list of key=value entries) with the positions of those parameters.
     * The query is split, never re-serialised, so every other parameter keeps its raw text.
     */
    function parseFlags(currentUrl) {
        var hashAt = currentUrl.indexOf('#');
        var fragment = hashAt === -1 ? '' : currentUrl.slice(hashAt);
        var beforeFragment = hashAt === -1 ? currentUrl : currentUrl.slice(0, hashAt);
        var queryAt = beforeFragment.indexOf('?');
        var path = queryAt === -1 ? beforeFragment : beforeFragment.slice(0, queryAt);
        var rawQuery = queryAt === -1 ? '' : beforeFragment.slice(queryAt + 1);
        var segments = rawQuery === '' ? [] : rawQuery.split('&');
        var entries = [];
        var flagsAt = [];

        for (var i = 0; i < segments.length; i++) {
            var params = new URLSearchParams(segments[i]);
            if (!params.has('flags')) continue;
            flagsAt.push(i);
            var parts = (params.get('flags') || '').split(',');
            for (var j = 0; j < parts.length; j++) {
                if (parts[j] !== '') entries.push(parts[j]);
            }
        }

        return { path: path, segments: segments, fragment: fragment, entries: entries, flagsAt: flagsAt };
    }

    /**
     * True when the URL's first themeOption entry is themeOption=darkmode.
     * @param {string} currentUrl
     * @returns {boolean}
     */
    function isDarkUrl(currentUrl) {
        var entries = parseFlags(currentUrl).entries;
        for (var i = 0; i < entries.length; i++) {
            if (flagEntryKey(entries[i]) === THEME_OPTION_KEY) return entries[i] === THEME_OPTION_DARK_ENTRY;
        }
        return false;
    }

    /**
     * Build the URL that puts the MDA shell in the given theme. Pure: it reads and writes nothing.
     * Hand-synced copy of buildMdaThemeUrl (themeStorage.ts); themeMenuUrlParity.test.ts guards it.
     *
     * Dark sets the themeOption=darkmode entry of the 'flags' parameter (replacing any other themeOption entry
     * in place, or appending it); light removes the themeOption entry and removes 'flags' when it becomes
     * empty. Other entries keep their order, a repeated 'flags' parameter is merged into the first, the
     * #fragment stays after the query, and every other parameter keeps its raw text.
     *
     * @param {string} currentUrl - The absolute URL of the top window
     * @param {string} theme - 'light' or 'dark'
     * @returns {string|null} The URL to navigate to, or null for no change
     */
    Spaarke.Theme.buildThemeUrl = function(currentUrl, theme) {
        try {
            new URL(currentUrl); // only an absolute URL can be navigated to
        } catch (e) {
            return null;
        }

        var parsed = parseFlags(currentUrl);
        var before = parsed.entries;
        var segments = parsed.segments;
        var flagsAt = parsed.flagsAt;
        var wantDark = theme === 'dark';
        var after = [];
        var placed = false;
        var i;

        // Dark: the first themeOption entry becomes themeOption=darkmode and any other is dropped; with none,
        // append. Light: every themeOption entry is dropped.
        for (i = 0; i < before.length; i++) {
            if (flagEntryKey(before[i]) !== THEME_OPTION_KEY) {
                after.push(before[i]);
            } else if (wantDark && !placed) {
                after.push(THEME_OPTION_DARK_ENTRY);
                placed = true;
            }
        }
        if (wantDark && !placed) after.push(THEME_OPTION_DARK_ENTRY);

        // Already as wanted: no change, and no rewrite for an encoding difference alone.
        var same = after.length === before.length;
        for (i = 0; same && i < after.length; i++) {
            if (after[i] !== before[i]) same = false;
        }
        if (same) return null;

        // Each entry is encoded and the entries are joined with a literal comma: the list form Microsoft
        // documents (flags=A=true,B=true), with the "=" encoded as the existing, verified themeOption%3Ddarkmode is.
        var encoded = [];
        for (i = 0; i < after.length; i++) encoded.push(encodeURIComponent(after[i]));
        var flagsSegment = after.length > 0 ? 'flags=' + encoded.join(',') : null;
        var next = [];
        for (i = 0; i < segments.length; i++) {
            if (flagsAt.indexOf(i) === -1) next.push(segments[i]);
            else if (i === flagsAt[0] && flagsSegment !== null) next.push(flagsSegment);
        }
        if (flagsAt.length === 0 && flagsSegment !== null) {
            if (next.length > 0 && next[next.length - 1] === '') next.pop(); // a trailing "&"
            next.push(flagsSegment);
        }

        var query = next.join('&');
        return parsed.path + (query === '' ? '' : '?' + query) + parsed.fragment;
    };

    /**
     * Set theme - called by ribbon menu items
     * Uses Power Platform URL flag to toggle MDA dark mode
     * @param {string} theme - Theme to set ('light' or 'dark'; any other value, such as 'auto'
     *   from a ribbon button not yet removed, is stored as 'light')
     */
    Spaarke.Theme.setTheme = function(theme) {
        if (VALID_THEMES.indexOf(theme) === -1) {
            console.warn('[Spaarke.Theme] Unknown theme, using light:', theme);
        }
        theme = theme === 'dark' ? 'dark' : 'light';

        try {
            localStorage.setItem(STORAGE_KEY, theme);
        } catch (e) {
            // Blocked storage: the theme is not kept on this device (reads as light); never throw (NFR-03)
        }
        // Local change stamp (spec FR-11): a Dataverse value wins on load only if it is newer.
        try {
            localStorage.setItem(CHANGED_AT_KEY, String(Date.now()));
        } catch (e) {
            // Blocked storage reads as "no stamp"
        }
        console.log('[Spaarke.Theme] Theme set to:', theme);

        // Dispatch custom event for same-tab listeners (PCF controls)
        window.dispatchEvent(new CustomEvent('spaarke-theme-change', {
            detail: { theme: theme }
        }));

        // Persist to Dataverse for cross-device sync; the shell reload below waits for it (spec FR-11)
        var persisting = persistToDataverse(theme);

        // Apply MDA dark mode via URL flag
        // Use top.location to navigate main window (web resources run in iframe context)
        var topWindow = window.top || window;
        var currentUrl = topWindow.location.href;
        // null = the URL already carries the right flag; otherwise reload into the new theme
        var newUrl = Spaarke.Theme.buildThemeUrl(currentUrl, theme);

        console.log('[Spaarke.Theme] Current URL:', currentUrl);

        if (newUrl !== null) {
            navigateAfterPersist(persisting, topWindow, newUrl);
        }
    };

    /**
     * Navigate the top window once the Dataverse write settles, or after PERSIST_TIMEOUT_MS,
     * whichever is first (spec FR-11, NFR-02). Navigates exactly once.
     */
    function navigateAfterPersist(persisting, topWindow, newUrl) {
        var navigated = false;
        var navigate = function() {
            if (navigated) return;
            navigated = true;
            clearTimeout(timer);
            console.log('[Spaarke.Theme] Navigating to:', newUrl);
            topWindow.location.href = newUrl;
        };
        var timer = setTimeout(navigate, PERSIST_TIMEOUT_MS);
        persisting.then(navigate, navigate);
    }

    /**
     * Check if theme is currently selected
     * Note: Not required for Button elements per Fluent V9 pattern,
     * but included for potential future use.
     * @param {string} theme - Theme to check
     * @returns {boolean} True if this theme is selected
     */
    Spaarke.Theme.isSelected = function(theme) {
        return getStoredTheme() === theme;
    };

    /**
     * The stored theme: 'dark' only when 'dark' is stored; anything else, or blocked storage, is 'light' (NFR-03).
     * @returns {string} 'light' or 'dark'
     */
    function getStoredTheme() {
        try {
            return localStorage.getItem(STORAGE_KEY) === 'dark' ? 'dark' : 'light';
        } catch (e) {
            return 'light';
        }
    }

    /**
     * Enable rule - always enabled
     * Called by ribbon enable rules
     * SIDE EFFECT: Enforces theme on every ribbon load (all pages including entity views)
     * @returns {boolean} Always returns true
     */
    Spaarke.Theme.isEnabled = function() {
        // Enforce theme whenever ribbon loads - runs on every page including entity views
        Spaarke.Theme.init();
        return true;
    };

    /**
     * Auto-initialize: Check localStorage and redirect if needed
     * This runs when the script loads - call Spaarke.Theme.init() from form onLoad
     */
    Spaarke.Theme.init = function() {
        var topWindow = window.top || window;
        var currentUrl = topWindow.location.href;
        var storedTheme = getStoredTheme();
        var hasDarkFlag = isDarkUrl(currentUrl);
        // null = the URL already matches the stored theme; otherwise it needs the flag added or removed
        var newUrl = Spaarke.Theme.buildThemeUrl(currentUrl, storedTheme);

        console.log('[Spaarke.Theme] Init - stored theme:', storedTheme, 'hasDarkFlag:', hasDarkFlag);

        if (newUrl !== null) {
            console.log(
                storedTheme === 'dark'
                    ? '[Spaarke.Theme] Auto-redirecting to dark mode:'
                    : '[Spaarke.Theme] Auto-redirecting to light mode:',
                newUrl
            );
            topWindow.location.href = newUrl;
            return;
        }

        // No redirect needed - update the logo for current theme
        Spaarke.Theme.initLogo();
    };

    /**
     * Update the app header logo based on current theme
     * Swaps between colored logo (light mode) and white logo (dark mode)
     */
    Spaarke.Theme.updateLogo = function() {
        var topWindow = window.top || window;
        var currentUrl = topWindow.location.href;
        var isDarkMode = isDarkUrl(currentUrl);

        // Find the app header logo image
        // MDA header logo is typically in the navbar area
        // Use specific selectors first, then generic ones
        var specificSelectors = [
            'img[src*="spaarkelogo"]',
            'img[src*="sprk_spaarke"]'
        ];
        var genericSelectors = [
            '[data-id="navbar-container"] img',
            '.pa-s img[alt*="logo" i]',
            '.navBarArea img'
        ];

        var logoImg = null;
        var foundViaSpecific = false;
        var doc = topWindow.document;

        // Try specific selectors first
        for (var i = 0; i < specificSelectors.length; i++) {
            logoImg = doc.querySelector(specificSelectors[i]);
            if (logoImg) {
                foundViaSpecific = true;
                break;
            }
        }

        // Fall back to generic selectors
        if (!logoImg) {
            for (var i = 0; i < genericSelectors.length; i++) {
                logoImg = doc.querySelector(genericSelectors[i]);
                if (logoImg) break;
            }
        }

        if (!logoImg) {
            console.log('[Spaarke.Theme] Logo image not found, will retry...');
            return false;
        }

        var currentSrc = logoImg.src || '';
        var targetLogo = isDarkMode ? LOGO_DARK : LOGO_LIGHT;

        // Check if logo already correct
        if (currentSrc.indexOf(targetLogo) !== -1) {
            console.log('[Spaarke.Theme] Logo already set to:', targetLogo);
            return true;
        }

        // Build the new logo URL
        var newSrc;
        if (isDarkMode && currentSrc.indexOf(LOGO_LIGHT) !== -1) {
            // Switching from light to dark - simple replace
            newSrc = currentSrc.replace(LOGO_LIGHT, LOGO_DARK);
        } else if (!isDarkMode && currentSrc.indexOf(LOGO_DARK) !== -1) {
            // Switching from dark to light - simple replace
            newSrc = currentSrc.replace(LOGO_DARK, LOGO_LIGHT);
        } else if (foundViaSpecific) {
            // Found a Spaarke logo but pattern didn't match - extract and rebuild
            // Handle case where logo might have query params or different format
            // Match both: sprk_spaarkelogoallwhite and sprk_spaarkefulllogoSVG
            var logoMatch = currentSrc.match(/sprk_spaarke[a-zA-Z]*/i);
            if (logoMatch) {
                newSrc = currentSrc.replace(logoMatch[0], targetLogo);
            } else {
                // Shouldn't happen but fallback to current src modification
                newSrc = currentSrc.replace(/\/[^\/]+$/, '/' + targetLogo);
            }
        } else {
            // Found via generic selector - construct full web resource URL
            // Extract org URL from current page URL
            var orgUrl = topWindow.location.origin;
            newSrc = orgUrl + '/WebResources/' + targetLogo;
            console.log('[Spaarke.Theme] Constructing web resource URL:', newSrc);
        }

        console.log('[Spaarke.Theme] Switching logo from', currentSrc, 'to', newSrc);
        logoImg.src = newSrc;
        return true;
    };

    /**
     * Initialize logo with retries (DOM may not be ready immediately)
     */
    Spaarke.Theme.initLogo = function() {
        var attempts = 0;
        var maxAttempts = 10;

        var tryUpdateLogo = function() {
            attempts++;
            if (Spaarke.Theme.updateLogo()) {
                console.log('[Spaarke.Theme] Logo updated successfully');
            } else if (attempts < maxAttempts) {
                setTimeout(tryUpdateLogo, 500);
            } else {
                console.log('[Spaarke.Theme] Logo update failed after', maxAttempts, 'attempts');
            }
        };

        // Start trying after a short delay to let DOM render
        setTimeout(tryUpdateLogo, 300);
    };

    // =========================================================================
    // Dataverse Theme Persistence (setTheme waits for it, at most PERSIST_TIMEOUT_MS)
    // =========================================================================

    var PREFERENCE_TYPE_THEME = 100000003;
    // sprk_userpreferences table names (as on dev and in SpaarkeMaster/Entities/sprk_UserPreferences)
    var PREFERENCES_ENTITY = 'sprk_userpreferences';
    var PREFERENCES_ID = 'sprk_userpreferencesid';

    function errorMessage(err) {
        return err && err.message ? err.message : err;
    }

    /**
     * Persist theme preference to Dataverse for cross-device sync.
     * Uses Xrm.WebApi directly (plain JS web resource cannot import shared lib).
     * Silently no-ops if Xrm.WebApi or user context unavailable.
     * @param {string} theme - Theme value to persist
     * @returns {Promise} Resolves when the write settles (or at once when there is nothing to write).
     *   Never rejects (spec NFR-03).
     */
    function persistToDataverse(theme) {
        try {
            var xrm = (window.top && window.top.Xrm) || window.Xrm;
            if (!xrm || !xrm.WebApi || !xrm.Utility) return Promise.resolve();

            var userId = xrm.Utility.getGlobalContext().userSettings.userId;
            // Strip braces from GUID
            userId = userId.replace(/[{}]/g, '');

            var select = PREFERENCES_ID;
            var filter = '_sprk_userid_value eq ' + userId + ' and sprk_preferencetype eq ' + PREFERENCE_TYPE_THEME;
            var query = '?$select=' + select + '&$filter=' + filter + '&$top=1';

            return Promise.resolve(xrm.WebApi.retrieveMultipleRecords(PREFERENCES_ENTITY, query, 1)).then(
                function(result) {
                    if (result.entities.length > 0) {
                        // Update existing
                        var id = result.entities[0][PREFERENCES_ID];
                        return Promise.resolve(xrm.WebApi.updateRecord(PREFERENCES_ENTITY, id, {
                            sprk_preferencevalue: theme
                        })).then(
                            function() { console.log('[Spaarke.Theme] Persisted to Dataverse'); },
                            function(err) { console.warn('[Spaarke.Theme] Dataverse update failed:', errorMessage(err)); }
                        );
                    }
                    // Create new
                    return Promise.resolve(xrm.WebApi.createRecord(PREFERENCES_ENTITY, {
                        sprk_preferencetype: PREFERENCE_TYPE_THEME,
                        sprk_preferencevalue: theme,
                        'sprk_UserId@odata.bind': '/systemusers(' + userId + ')'
                    })).then(
                        function() { console.log('[Spaarke.Theme] Created preference in Dataverse'); },
                        function(err) { console.warn('[Spaarke.Theme] Dataverse create failed:', errorMessage(err)); }
                    );
                },
                function(err) { console.warn('[Spaarke.Theme] Dataverse query failed:', errorMessage(err)); }
            ).then(null, function() {
                // Never reject to setTheme (e.g. an unexpected result shape)
            });
        } catch (e) {
            // Dataverse unavailable — localStorage still has the preference
            return Promise.resolve();
        }
    }

    console.log('[Spaarke.Theme] Theme menu handler loaded');

})();
