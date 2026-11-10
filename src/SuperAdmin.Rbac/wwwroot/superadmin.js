/* SuperAdmin.Rbac admin panel behaviour. No inline scripts, so a strict CSP works. */
(function () {
    'use strict';

    function onReady(fn) {
        if (document.readyState !== 'loading') { fn(); } else { document.addEventListener('DOMContentLoaded', fn); }
    }

    onReady(function () {
        // Sidebar toggle (same body classes as the Laravel super-admin theme).
        var toggle = document.getElementById('menu-toggle');
        if (toggle) {
            toggle.addEventListener('click', function () {
                if (window.innerWidth < 576) {
                    document.body.classList.toggle('side-menu-open');
                    document.body.classList.remove('side-menu-closed');
                } else {
                    document.body.classList.toggle('side-menu-closed');
                    document.body.classList.remove('side-menu-open');
                }
            });
        }

        // Sidebar search: filters the (already permission-filtered) menu in place.
        var search = document.getElementById('sa-menu-search');
        if (search) {
            search.addEventListener('input', function () {
                var term = search.value.trim().toLowerCase();
                var items = document.querySelectorAll('#menu [data-sa-menu-item]');
                items.forEach(function (li) {
                    if (!term) { li.classList.remove('sa-hidden'); return; }
                    var match = li.textContent.toLowerCase().indexOf(term) >= 0;
                    li.classList.toggle('sa-hidden', !match);
                    if (match) {
                        var sub = li.querySelector('ul.collapse');
                        if (sub) { sub.classList.add('show'); }
                    }
                });
            });
        }

        document.querySelectorAll('form[data-sa-no-submit]').forEach(function (form) {
            form.addEventListener('submit', function (e) { e.preventDefault(); });
        });

        // Confirmation for destructive forms: <form data-confirm="Delete?">
        document.querySelectorAll('form[data-confirm]').forEach(function (form) {
            form.addEventListener('submit', function (e) {
                if (!window.confirm(form.getAttribute('data-confirm'))) { e.preventDefault(); }
            });
        });

        // "Select all" per group: <input data-check-group="Posts"> toggles <input data-group="Posts">
        document.querySelectorAll('[data-check-group]').forEach(function (master) {
            master.addEventListener('change', function () {
                var group = master.getAttribute('data-check-group');
                document.querySelectorAll('input[data-group]').forEach(function (cb) {
                    if (cb.getAttribute('data-group') === group) { cb.checked = master.checked; }
                });
            });
        });

        // Live icon preview: <input data-icon-input> next to <i data-icon-preview>
        document.querySelectorAll('[data-icon-input]').forEach(function (input) {
            var preview = document.querySelector('[data-icon-preview]');
            var update = function () { if (preview) { preview.className = input.value || 'icon-bars'; } };
            input.addEventListener('input', update);
            update();
        });
        document.querySelectorAll('[data-icon-choice]').forEach(function (btn) {
            btn.addEventListener('click', function () {
                var input = document.querySelector('[data-icon-input]');
                if (input) { input.value = btn.getAttribute('data-icon-choice'); input.dispatchEvent(new Event('input')); }
            });
        });
    });
})();
