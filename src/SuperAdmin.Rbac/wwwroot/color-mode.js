/* SuperAdmin.Rbac colour mode (SuperAdmin:UI:ColorMode). Loaded in <head> so the page never flashes the wrong theme.
   <script src=".../color-mode.js" data-color-mode="dark|auto"></script>. No inline script, so a strict CSP works. */
(function () {
    'use strict';
    var script = document.currentScript;
    var mode = (script && script.getAttribute('data-color-mode')) || 'light';
    var root = document.documentElement;
    var media = window.matchMedia ? window.matchMedia('(prefers-color-scheme: dark)') : null;

    function apply() {
        var theme = mode === 'auto' ? (media && media.matches ? 'dark' : 'light') : mode;
        if (root.getAttribute('data-bs-theme') !== theme) { root.setAttribute('data-bs-theme', theme); }
    }

    apply();
    if (mode === 'auto' && media) {
        if (media.addEventListener) { media.addEventListener('change', apply); } else if (media.addListener) { media.addListener(apply); }
    }

    // Blazor enhanced navigation can reset the <html> attributes. Put the theme back.
    if (window.MutationObserver) {
        new MutationObserver(apply).observe(root, { attributes: true, attributeFilter: ['data-bs-theme'] });
    }
})();
