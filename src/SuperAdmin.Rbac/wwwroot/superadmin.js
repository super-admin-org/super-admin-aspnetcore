/* SuperAdmin.Rbac admin panel behaviour. No inline scripts, so a strict CSP works.
   Every handler is delegated from document, so it keeps working when Blazor replaces the markup. */
(function () {
    'use strict';

    function closest(target, selector) {
        return target && target.closest ? target.closest(selector) : null;
    }

    // Sidebar toggle (same body classes as the Laravel super-admin theme).
    document.addEventListener('click', function (e) {
        if (!closest(e.target, '#menu-toggle')) { return; }
        if (window.innerWidth < 576) {
            document.body.classList.toggle('side-menu-open');
            document.body.classList.remove('side-menu-closed');
        } else {
            document.body.classList.toggle('side-menu-closed');
            document.body.classList.remove('side-menu-open');
        }
    });

    // Sidebar search: filters the (already permission-filtered) menu in place.
    function filterMenu(search) {
        var term = search.value.trim().toLowerCase();
        document.querySelectorAll('#menu [data-sa-menu-item]').forEach(function (li) {
            if (!term) { li.classList.remove('sa-hidden'); return; }
            var match = li.textContent.toLowerCase().indexOf(term) >= 0;
            li.classList.toggle('sa-hidden', !match);
            if (match) {
                var sub = li.querySelector('ul.collapse');
                if (sub) { sub.classList.add('show'); }
            }
        });
    }

    // Live icon preview: <input data-icon-input> next to <i data-icon-preview>
    function updateIconPreview(input) {
        var preview = document.querySelector('[data-icon-preview]');
        if (preview) { preview.className = input.value || 'icon-bars'; }
    }

    document.addEventListener('input', function (e) {
        var target = e.target;
        if (target.id === 'sa-menu-search') { filterMenu(target); }
        if (target.hasAttribute && target.hasAttribute('data-icon-input')) { updateIconPreview(target); }
    });

    document.addEventListener('click', function (e) {
        var btn = closest(e.target, '[data-icon-choice]');
        if (!btn) { return; }
        var input = document.querySelector('[data-icon-input]');
        if (input) { input.value = btn.getAttribute('data-icon-choice'); input.dispatchEvent(new Event('input', { bubbles: true })); }
    });

    document.addEventListener('submit', function (e) {
        var form = e.target;
        // <form data-sa-no-submit> never submits (the sidebar search box).
        if (form.hasAttribute('data-sa-no-submit')) { e.preventDefault(); return; }
        // Confirmation for destructive forms: <form data-confirm="Delete?">, or on one submit button of the form.
        var message = (e.submitter && e.submitter.getAttribute('data-confirm')) || form.getAttribute('data-confirm');
        if (message && !window.confirm(message)) { e.preventDefault(); }
    });

    // "Select all" per group: <input data-check-group="Posts"> toggles <input data-group="Posts">
    document.addEventListener('change', function (e) {
        var master = e.target;
        if (!master.hasAttribute || !master.hasAttribute('data-check-group')) { return; }
        var group = master.getAttribute('data-check-group');
        document.querySelectorAll('input[data-group]').forEach(function (cb) {
            if (cb.getAttribute('data-group') === group) { cb.checked = master.checked; }
        });
    });

    function onReady(fn) {
        if (document.readyState !== 'loading') { fn(); } else { document.addEventListener('DOMContentLoaded', fn); }
    }

    onReady(function () {
        document.querySelectorAll('[data-icon-input]').forEach(updateIconPreview);
    });
})();
