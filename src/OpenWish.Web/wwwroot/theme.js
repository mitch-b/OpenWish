// Theme preference: "light", "dark", or "system" (follows the OS). The stored value lives in
// localStorage["theme"]; a missing or unknown value means "system". This script loads
// synchronously in <head> so the resolved theme is applied before the first paint.
window.theme = (function () {
    var STORAGE_KEY = 'theme';
    var preferences = ['light', 'dark', 'system'];
    var _themeHandlers = new WeakMap();
    var systemQuery = null;
    // Holds the choice when localStorage is unavailable or rejects writes, so refreshes keep it.
    var memoryPreference = null;
    try { systemQuery = window.matchMedia('(prefers-color-scheme: dark)'); } catch (e) { /* no-op */ }

    function getPreference() {
        if (memoryPreference !== null) return memoryPreference;
        try {
            var stored = localStorage.getItem(STORAGE_KEY);
            return preferences.indexOf(stored) >= 0 ? stored : 'system';
        } catch (e) { return 'system'; }
    }

    function resolve(preference) {
        if (preference === 'light' || preference === 'dark') return preference;
        return systemQuery && systemQuery.matches ? 'dark' : 'light';
    }

    function applyResolved(theme) {
        var root = document.documentElement;
        var changed = root.dataset.theme !== theme;
        root.dataset.theme = theme;
        root.classList.toggle('dark', theme === 'dark');
        if (document.body) document.body.classList.toggle('dark', theme === 'dark');
        return changed;
    }

    function notify() {
        try {
            window.dispatchEvent(new CustomEvent('theme:changed', {
                detail: { theme: getCurrent(), preference: getPreference() }
            }));
        } catch (e) { /* no-op */ }
    }

    function refresh() {
        applyResolved(resolve(getPreference()));
    }

    function setPreference(preference) {
        if (preferences.indexOf(preference) < 0) preference = 'system';
        var persisted = false;
        try {
            localStorage.setItem(STORAGE_KEY, preference);
            persisted = localStorage.getItem(STORAGE_KEY) === preference;
        } catch (e) { /* storage blocked */ }
        memoryPreference = persisted ? null : preference;
        document.cookie = 'ow_theme=' + preference + ';path=/;SameSite=Lax;max-age=31536000';
        applyResolved(resolve(preference));
        notify();
        return preference;
    }

    function getCurrent() {
        return document.documentElement.dataset.theme || resolve(getPreference());
    }

    function registerChangeHandler(dotNetObj) {
        if (!dotNetObj) return;
        var handler = function (e) {
            try { dotNetObj.invokeMethodAsync('OnThemeChanged', e.detail.preference); } catch (err) { /* no-op */ }
        };
        window.addEventListener('theme:changed', handler);
        _themeHandlers.set(dotNetObj, handler);
    }

    function unregisterChangeHandler(dotNetObj) {
        if (!dotNetObj) return;
        var handler = _themeHandlers.get(dotNetObj);
        if (handler) {
            window.removeEventListener('theme:changed', handler);
            _themeHandlers.delete(dotNetObj);
        }
    }

    // Follow live OS changes while the preference is "system".
    if (systemQuery) {
        var onSystemChange = function () {
            if (getPreference() === 'system' && applyResolved(resolve('system'))) notify();
        };
        if (systemQuery.addEventListener) systemQuery.addEventListener('change', onSystemChange);
        else if (systemQuery.addListener) systemQuery.addListener(onSystemChange);
    }

    // Other tabs changing the preference apply it here too.
    window.addEventListener('storage', function (e) {
        if (e.key === STORAGE_KEY || e.key === null) {
            refresh();
            notify();
        }
    });

    return {
        getPreference: getPreference,
        setPreference: setPreference,
        getCurrent: getCurrent,
        refresh: refresh,
        registerChangeHandler: registerChangeHandler,
        unregisterChangeHandler: unregisterChangeHandler
    };
})();

window.theme.refresh();

// Global wrappers for Blazor JS interop.
window.themeGetPreference = function () { return window.theme.getPreference(); };
window.themeSetPreference = function (preference) { return window.theme.setPreference(preference); };
window.themeRegisterChangeHandler = function (dotNetObj) { return window.theme.registerChangeHandler(dotNetObj); };
window.themeUnregisterChangeHandler = function (dotNetObj) { return window.theme.unregisterChangeHandler(dotNetObj); };

// Keep the body class in sync once it exists, and reapply after Blazor enhanced navigation
// or history changes in case a re-render dropped the root attributes.
document.addEventListener('DOMContentLoaded', function () { window.theme.refresh(); });
document.addEventListener('blazor:navigation-end', function () { window.theme.refresh(); });
(function () {
    ['pushState', 'replaceState'].forEach(function (method) {
        var original = history[method];
        if (!original) return;
        history[method] = function () {
            var result = original.apply(this, arguments);
            window.theme.refresh();
            return result;
        };
    });
    window.addEventListener('popstate', function () { window.theme.refresh(); });
})();

// Guard against accidental removal of data-theme.
try {
    new MutationObserver(function () {
        if (!document.documentElement.dataset.theme) window.theme.refresh();
    }).observe(document.documentElement, { attributes: true, attributeFilter: ['data-theme'] });
} catch (e) { /* no-op */ }
