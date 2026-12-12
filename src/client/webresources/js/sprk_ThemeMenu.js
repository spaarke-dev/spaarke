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

    // A record form shown in a dialog over another page (owner, 2026-12-06): the shell reload replaces the top page and
    // would drop the dialog, so setTheme notes the record here and the reloaded page reopens it (resumeDialogRecord).
    // Same key, shape and age limit as RESUME_DIALOG_RECORD_KEY in themeStorage.ts (the Console reopens it there);
    // themeMenuDialogResume.test.ts runs the two together.
    var RESUME_KEY = 'spaarke-theme-resume-record';
    var RESUME_MAX_AGE_MS = 30000;
    var BARE_GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;
    var LOGICAL_NAME = /^[a-z][a-z0-9_]*$/;
    // The standard record dialog (ADR-050 Layout 1): 85% x 85%, centred
    var RECORD_DIALOG_OPTIONS = {
        target: 2,
        position: 1,
        width: { value: 85, unit: '%' },
        height: { value: 85, unit: '%' }
    };

    // Logo web resource names (spec FR-26): black in Light, white in Dark
    var LOGO_LIGHT = 'sprk_SpaarkeBlackFullLogoSVG';   // Black logo for light mode
    var LOGO_DARK = 'sprk_spaarkelogoallwhite';        // White logo for dark mode
    // The grey logo the app theme may still be configured with: recognised so the swap still replaces it
    var LOGO_LIGHT_LEGACY = 'sprk_spaarkefulllogoSVG';
    // Matches any of the three Spaarke logo names in an image src, whatever its letter case
    var LOGO_NAME_PATTERN = new RegExp([LOGO_LIGHT, LOGO_DARK, LOGO_LIGHT_LEGACY].join('|'), 'i');

    /** querySelector that returns null instead of throwing (e.g. a selector the browser rejects). */
    function queryOne(doc, selector) {
        try {
            return doc.querySelector(selector);
        } catch (e) {
            return null;
        }
    }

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

    /** A GUID as bare lower case, or '' for anything else. */
    function bareGuid(id) {
        var clean = typeof id === 'string' ? id.replace(/[{}]/g, '').trim().toLowerCase() : '';
        return BARE_GUID.test(clean) ? clean : '';
    }

    /**
     * The record of a saved form that is NOT the top page's own record: a form in a dialog (or a side pane) over a
     * list, another record, the Console or a dashboard. Null for a list's grid control, a full-page form, a new record
     * that has no id yet, or anything unexpected. Never throws.
     * @param {object} primaryControl - The ribbon's PrimaryControl: a form context on a form bar, a grid on a list bar
     * @param {string} topUrl - The top window's URL
     * @returns {{entityName: string, entityId: string}|null}
     */
    function dialogRecordOf(primaryControl, topUrl) {
        try {
            var entity = primaryControl && primaryControl.data && primaryControl.data.entity;
            if (!entity || typeof entity.getEntityName !== 'function' || typeof entity.getId !== 'function') return null;
            var entityName = String(entity.getEntityName() || '').trim().toLowerCase();
            var entityId = bareGuid(entity.getId());
            if (!LOGICAL_NAME.test(entityName) || entityId === '') return null;

            var params = new URL(topUrl).searchParams;
            var topIsThisRecord = bareGuid(params.get('id') || '') === entityId &&
                String(params.get('etn') || '').toLowerCase() === entityName;
            return topIsThisRecord ? null : { entityName: entityName, entityId: entityId };
        } catch (e) {
            return null;
        }
    }

    /** Note the dialog's record for the reloaded page. Blocked storage: nothing is noted (NFR-03). */
    function rememberDialogRecord(topWindow, record, theme) {
        try {
            topWindow.sessionStorage.setItem(RESUME_KEY, JSON.stringify({
                entityName: record.entityName,
                entityId: record.entityId,
                theme: theme,
                at: Date.now()
            }));
        } catch (e) {
            // The reload still happens; the dialog is not reopened
        }
    }

    /**
     * Take (read and remove) the noted dialog record. Returned only when it is well formed, at most RESUME_MAX_AGE_MS
     * old, and its theme is the one this page is in: a reload the user cancelled leaves the old theme, so a later page
     * never opens a stale dialog. Never throws.
     */
    function takeDialogRecord(topWindow, currentUrl) {
        var raw = null;
        try {
            raw = topWindow.sessionStorage.getItem(RESUME_KEY);
            if (raw === null) return null;
            topWindow.sessionStorage.removeItem(RESUME_KEY);
        } catch (e) {
            return null;
        }
        try {
            var noted = JSON.parse(raw);
            var entityName = noted && typeof noted.entityName === 'string' ? noted.entityName : '';
            var entityId = noted ? bareGuid(noted.entityId) : '';
            var age = Date.now() - (noted ? Number(noted.at) : NaN);
            var themeMatches = (noted && noted.theme === 'dark') === isDarkUrl(currentUrl);
            if (!LOGICAL_NAME.test(entityName) || entityId === '' || !(age >= 0 && age <= RESUME_MAX_AGE_MS) || !themeMatches) {
                return null;
            }
            return { entityName: entityName, entityId: entityId };
        } catch (e) {
            return null;
        }
    }

    /**
     * Reopen, in the standard record dialog, the record whose dialog a theme change closed (owner, 2026-12-06).
     * Called by init once the page is in the stored theme. Does nothing when no record is noted. Never throws.
     * @returns {boolean} True when a dialog was requested
     */
    Spaarke.Theme.resumeDialogRecord = function() {
        try {
            var topWindow = window.top || window;
            var record = takeDialogRecord(topWindow, topWindow.location.href);
            if (!record) return false;
            var xrm = topWindow.Xrm || window.Xrm;
            if (!xrm || !xrm.Navigation || typeof xrm.Navigation.navigateTo !== 'function') return false;
            console.log('[Spaarke.Theme] Reopening the record dialog closed by the theme change:', record.entityName);
            Promise.resolve(xrm.Navigation.navigateTo(
                { pageType: 'entityrecord', entityName: record.entityName, entityId: record.entityId },
                RECORD_DIALOG_OPTIONS
            )).then(null, function(err) {
                console.warn('[Spaarke.Theme] Could not reopen the record dialog:', errorMessage(err));
            });
            return true;
        } catch (e) {
            return false;
        }
    };

    /**
     * Set theme - called by ribbon menu items
     * Uses Power Platform URL flag to toggle MDA dark mode
     * @param {string} theme - Theme to set ('light' or 'dark'; any other value, such as 'auto'
     *   from a ribbon button not yet removed, is stored as 'light')
     * @param {object} [primaryControl] - The ribbon's PrimaryControl. When it is a saved record's form shown in a
     *   dialog over another page, that record is reopened in a dialog after the reload (owner, 2026-12-06).
     */
    Spaarke.Theme.setTheme = function(theme, primaryControl) {
        if (VALID_THEMES.indexOf(theme) === -1) {
            console.warn('[Spaarke.Theme] Unknown theme, using light:', theme);
        }
        theme = theme === 'dark' ? 'dark' : 'light';

        // A switch that reloads the page would lose a record form's unsaved edits (owner, 2026-12-11): ask first.
        // "Save and switch" saves, then switches only if the save succeeded; Cancel changes nothing.
        var reloadUrl = Spaarke.Theme.buildThemeUrl((window.top || window).location.href, theme);
        if (reloadUrl !== null && hasUnsavedEdits(primaryControl)) {
            confirmSaveThenSwitch(primaryControl).then(function(proceed) {
                if (proceed) applyTheme(theme, primaryControl);
            });
            return;
        }
        applyTheme(theme, primaryControl);
    };

    /** True when the ribbon's PrimaryControl is a record form with unsaved edits. Never throws (NFR-03). */
    function hasUnsavedEdits(primaryControl) {
        try {
            return !!(primaryControl && primaryControl.data && typeof primaryControl.data.getIsDirty === 'function' &&
                primaryControl.data.getIsDirty());
        } catch (e) {
            return false;
        }
    }

    /**
     * Ask whether to save the record before the theme reload. Resolves true when the switch should go ahead (the user
     * chose "Save and switch" and the save succeeded), false otherwise. A failed save stays on the page: the form shows
     * its own validation message. Without the confirm dialog API the switch is not blocked (NFR-03).
     */
    function confirmSaveThenSwitch(formContext) {
        var xrm = window.Xrm || (window.parent && window.parent.Xrm);
        if (!xrm || !xrm.Navigation || typeof xrm.Navigation.openConfirmDialog !== 'function') {
            return Promise.resolve(true);
        }
        return Promise.resolve(xrm.Navigation.openConfirmDialog({
            title: 'Unsaved changes',
            text: 'This record has unsaved changes. Changing the theme reloads the page. Save the record and switch?',
            confirmButtonLabel: 'Save and switch',
            cancelButtonLabel: 'Cancel'
        })).then(function(result) {
            if (!result || !result.confirmed) return false;
            return Promise.resolve(formContext.data.save()).then(function() {
                return true;
            }, function(error) {
                console.warn('[Spaarke.Theme] Save before the theme switch failed; theme not changed:', error);
                return false;
            });
        }, function() {
            return false;
        });
    }

    /** Store the theme, persist it, and reload into it (the former body of setTheme). */
    function applyTheme(theme, primaryControl) {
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
            var record = dialogRecordOf(primaryControl, currentUrl);
            if (record) rememberDialogRecord(topWindow, record, theme);
            navigateAfterPersist(persisting, topWindow, newUrl);
        }
    }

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
     * True when the page's record form has unsaved edits. init() runs from the ribbon enable rule with no form context,
     * so it asks the page's Xrm.Page (the top window's first: the reload replaces the top page). Never throws; false when
     * there is no form or no way to tell.
     */
    function pageFormIsDirty() {
        var hosts = [];
        try { if (window.top && window.top.Xrm) hosts.push(window.top.Xrm); } catch (e) { /* cross-origin top */ }
        if (window.Xrm) hosts.push(window.Xrm);
        for (var i = 0; i < hosts.length; i++) {
            try {
                var page = hosts[i].Page;
                if (page && page.data && typeof page.data.getIsDirty === 'function' && page.data.getIsDirty()) return true;
            } catch (e) { /* no form on this page */ }
        }
        return false;
    }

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
            // The theme changed elsewhere (another tab, or before a save): never reload over unsaved edits. The enable
            // rule runs again on the next command-bar refresh (after a save), and the reload happens then.
            if (pageFormIsDirty()) {
                console.log('[Spaarke.Theme] Theme reload deferred: the form has unsaved edits');
                return;
            }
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
        // A record dialog that the theme change closed opens again over this page
        Spaarke.Theme.resumeDialogRecord();
    };

    /**
     * Update the app header logo based on current theme (spec FR-26).
     * Sets only the `src` of the Spaarke logo image: the black logo in Light, the white one in Dark.
     * Dark is the parsed theme flag (isDarkUrl), not a substring match. Never throws.
     * @returns {boolean} True when the logo is (now) correct; false when the image was not found or on any error
     */
    Spaarke.Theme.updateLogo = function() {
        try {
            var topWindow = window.top || window;
            var currentUrl = topWindow.location.href;
            var isDarkMode = isDarkUrl(currentUrl);

            // Find the header logo image: only an image that names a Spaarke logo (any letter case).
            var selectors = [
                'img[src*="spaarkelogo" i]',
                'img[src*="sprk_spaarke" i]'
            ];

            var logoImg = null;
            var doc = topWindow.document;
            for (var i = 0; i < selectors.length; i++) {
                logoImg = queryOne(doc, selectors[i]);
                if (logoImg) break;
            }

            if (!logoImg) {
                return false;
            }

            var currentSrc = logoImg.src || '';
            var targetLogo = isDarkMode ? LOGO_DARK : LOGO_LIGHT;
            var nameMatch = LOGO_NAME_PATTERN.exec(currentSrc);

            // Check if logo already correct
            if (nameMatch && nameMatch[0].toLowerCase() === targetLogo.toLowerCase()) {
                console.log('[Spaarke.Theme] Logo already set to:', targetLogo);
                return true;
            }

            // Build the new logo URL
            // Swap only an image that already shows one of the three Spaarke logos (ADR-006 revision 2.2 (d)):
            // a header image with any other src (an org logo, a user photo) is never replaced. Not found yet
            // returns false so initLogo retries while the header loads.
            if (!nameMatch) {
                return false;
            }
            var newSrc = currentSrc.replace(nameMatch[0], targetLogo);

            console.log('[Spaarke.Theme] Switching logo from', currentSrc, 'to', newSrc);
            logoImg.src = newSrc;
            return true;
        } catch (e) {
            // Header DOM is unsupported ground: any failure means "not done", never an error to the caller
            return false;
        }
    };

    /**
     * Initialize logo with retries (DOM may not be ready immediately).
     * A missing image ends with one log line after the last attempt, never an error.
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
