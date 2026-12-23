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

    /* Menu tree. Items are <li data-sa-tree-item="id"> in nested lists. They move by dragging the handle (mouse, pen or
       touch) or with the arrow keys on it; "Save order" posts the whole tree as JSON. */
    var INDENT = 28; // the left padding of .sa-tree-list
    var drag = null;

    function treeOf(element) { return closest(element, '[data-sa-tree]'); }
    function rowOf(item) { return item.firstElementChild; }
    function listOf(item) { return item.querySelector(':scope > .sa-tree-list'); }
    function parentItem(item) { return closest(item.parentElement, '[data-sa-tree-item]'); }

    function depthOf(item) {
        var depth = 0;
        for (var p = parentItem(item); p; p = parentItem(p)) { depth++; }
        return depth;
    }

    function serialize(list) {
        return Array.prototype.map.call(list.children, function (item) {
            var id = item.getAttribute('data-sa-tree-item');
            // The menu has numbers; a tree of SuperAdmin.Panel may have keys of text (data-sa-tree-text).
            return { id: treeOf(item).hasAttribute('data-sa-tree-text') ? id : Number(id), children: serialize(listOf(item)) };
        });
    }

    function setOpen(item, open) {
        item.classList.toggle('sa-tree-closed', !open);
        rowOf(item).querySelector('[data-sa-tree-branch]').setAttribute('aria-expanded', String(open));
    }

    function refreshTree(tree) {
        tree.querySelectorAll('[data-sa-tree-item]').forEach(function (item) {
            var has = listOf(item).children.length > 0;
            // A tree that the admin may not order (data-sa-tree-fixed) keeps its handles hidden.
            rowOf(item).querySelector('[data-sa-tree-handle]').hidden = tree.hasAttribute('data-sa-tree-fixed');
            rowOf(item).querySelector('[data-sa-tree-branch]').hidden = !has;
            if (!has) { setOpen(item, true); }
        });
        tree.querySelectorAll('[data-sa-tree-toggle], [data-sa-tree-save]').forEach(function (button) {
            button.hidden = !tree.querySelector('[data-sa-tree-item]');
        });
        if (!tree.querySelector('[data-sa-tree-order]')) { return; }
        var order = JSON.stringify(serialize(tree.querySelector('[data-sa-tree-root]')));
        if (!tree.saSavedOrder) { tree.saSavedOrder = order; }
        var changed = order !== tree.saSavedOrder;
        tree.querySelector('[data-sa-tree-order]').value = order;
        tree.querySelector('[data-sa-tree-save]').disabled = !changed;
        tree.querySelector('[data-sa-tree-status]').textContent = changed ? 'The new order is not saved yet.' : '';
    }

    // The visible items from top to bottom, without the moving item and what is inside it.
    function visibleItems(tree, moving) {
        return Array.prototype.filter.call(tree.querySelectorAll('[data-sa-tree-item]'), function (item) {
            return !moving.contains(item) && rowOf(item).getClientRects().length > 0;
        });
    }

    // Puts the item between two visible items at the wanted depth, as far as its neighbours allow.
    function place(item, tree, above, below, wanted) {
        var highest = above ? depthOf(above) + 1 : 0;
        var lowest = below ? depthOf(below) : 0;
        var depth = Math.max(lowest, Math.min(highest, wanted));
        var before;
        var list;
        if (!above) {
            list = tree.querySelector('[data-sa-tree-root]');
            before = list.firstElementChild;
        } else if (depth === highest) {
            list = listOf(above);
            before = above.classList.contains('sa-tree-closed') ? null : list.firstElementChild;
            setOpen(above, true);
        } else {
            for (var d = highest - 1; d > depth; d--) { above = parentItem(above); }
            list = above.parentElement;
            before = above.nextElementSibling;
        }

        if (before === item) { before = item.nextElementSibling; }
        if (item.parentElement !== list || item.nextElementSibling !== before) { list.insertBefore(item, before); }
    }

    document.addEventListener('pointerdown', function (e) {
        var handle = closest(e.target, '[data-sa-tree-handle]');
        if (!handle || e.button !== 0) { return; }
        var item = closest(handle, '[data-sa-tree-item]');
        e.preventDefault();
        handle.focus();
        drag = { item: item, tree: treeOf(item), pointer: e.pointerId, x: e.clientX, depth: depthOf(item), start: item.nextElementSibling, list: item.parentElement };
        item.classList.add('sa-tree-dragging');
        document.body.classList.add('sa-tree-active');
    });

    document.addEventListener('pointermove', function (e) {
        if (!drag || e.pointerId !== drag.pointer) { return; }
        var items = visibleItems(drag.tree, drag.item);
        var index = items.findIndex(function (item) {
            var rect = rowOf(item).getBoundingClientRect();
            return e.clientY < rect.top + rect.height / 2;
        });
        if (index < 0) { index = items.length; }
        place(drag.item, drag.tree, items[index - 1], items[index], drag.depth + Math.round((e.clientX - drag.x) / INDENT));
        if (e.clientY < 60) { window.scrollBy(0, -12); }
        if (e.clientY > window.innerHeight - 60) { window.scrollBy(0, 12); }
    });

    function drop(e) {
        if (!drag || (e.pointerId !== undefined && e.pointerId !== drag.pointer)) { return; }
        var done = drag;
        drag = null;
        if (e.type !== 'pointerup') { done.list.insertBefore(done.item, done.start); } // cancelled: back to where it was
        done.item.classList.remove('sa-tree-dragging');
        document.body.classList.remove('sa-tree-active');
        refreshTree(done.tree);
        rowOf(done.item).querySelector('[data-sa-tree-handle]').focus();
    }

    document.addEventListener('pointerup', drop);
    document.addEventListener('pointercancel', drop);

    document.addEventListener('keydown', function (e) {
        if (drag && e.key === 'Escape') { drop(e); return; }
        var handle = closest(e.target, '[data-sa-tree-handle]');
        if (!handle || drag || ['ArrowUp', 'ArrowDown', 'ArrowLeft', 'ArrowRight'].indexOf(e.key) < 0) { return; }
        e.preventDefault();
        var item = closest(handle, '[data-sa-tree-item]');
        var list = item.parentElement;
        var previous = item.previousElementSibling;
        var parent = parentItem(item);
        if (e.key === 'ArrowUp' && previous) { list.insertBefore(item, previous); }
        if (e.key === 'ArrowDown' && item.nextElementSibling) { list.insertBefore(item.nextElementSibling, item); }
        if (e.key === 'ArrowRight' && previous) { setOpen(previous, true); listOf(previous).appendChild(item); }
        if (e.key === 'ArrowLeft' && parent) { parent.parentElement.insertBefore(item, parent.nextElementSibling); }
        refreshTree(treeOf(item));
        handle.focus();
    });

    document.addEventListener('click', function (e) {
        var branch = closest(e.target, '[data-sa-tree-branch]');
        if (branch) { setOpen(closest(branch, '[data-sa-tree-item]'), branch.getAttribute('aria-expanded') !== 'true'); }
        var all = closest(e.target, '[data-sa-tree-toggle]');
        if (all) {
            treeOf(all).querySelectorAll('[data-sa-tree-item]').forEach(function (item) {
                if (listOf(item).children.length) { setOpen(item, all.getAttribute('data-sa-tree-toggle') === 'open'); }
            });
        }
    });

    /* The user manual under each page. It stays closed on a page where the admin closed it, leaves out the steps whose
       part is not on the page, scrolls to a step's part when the step is clicked, and can put each step's number on its part. */
    var manual = null;
    var marks = [];
    var frame = 0;

    function closedKey(box) { return 'super-admin-manual-closed:' + box.getAttribute('data-manual-page'); }

    function isShown(element) { return element.getClientRects().length > 0; }

    function manualTarget(step) {
        var target = null;
        var selector = step.getAttribute('data-manual-step');
        try { target = selector ? document.querySelector(selector) : null; } catch (e) { /* not a selector: leave the step out */ }
        return target && !manual.contains(target) ? target : null;
    }

    // The step's part, or what holds it while the part itself is closed, such as an item of a closed menu.
    function visiblePart(element) {
        while (element && element !== document.body && !isShown(element)) { element = element.parentElement; }
        return element === document.body ? null : element;
    }

    function placeMarks() {
        marks.forEach(function (mark) {
            var rect = mark.target.getBoundingClientRect();
            mark.badge.hidden = !isShown(mark.target);
            mark.badge.style.top = Math.max(rect.top - 10, 0) + 'px';
            mark.badge.style.left = Math.max(rect.left - 10, 0) + 'px';
        });
    }

    function placeMarksLater() {
        if (!marks.length) { return; }
        cancelAnimationFrame(frame);
        frame = requestAnimationFrame(placeMarks);
    }

    function unmark() {
        marks.forEach(function (mark) {
            mark.badge.remove();
            mark.target.classList.remove('sa-manual-target');
        });
        marks = [];
    }

    // Runs again when the page changes: Blazor adds the manual, and the parts of the page, after this script ran.
    function refreshManual() {
        var box = document.querySelector('[data-manual-box]');
        document.querySelectorAll('[data-manual-open]').forEach(function (button) { button.hidden = !box; });
        if (box !== manual) {
            unmark();
            manual = box;
            try { if (box && localStorage.getItem(closedKey(box))) { box.open = false; } } catch (e) { /* storage is off */ }
        }

        if (!box) { return; }
        var steps = box.querySelectorAll('[data-manual-step]');
        steps.forEach(function (step) { step.hidden = !manualTarget(step); });
        var button = box.querySelector('[data-manual-mark]');
        if (button) { button.hidden = !Array.prototype.some.call(steps, function (step) { return !step.hidden; }); }
    }

    // "toggle" does not bubble, so listen while it goes down.
    document.addEventListener('toggle', function (e) {
        if (!manual || e.target !== manual) { return; }
        try {
            if (manual.open) { localStorage.removeItem(closedKey(manual)); } else { localStorage.setItem(closedKey(manual), '1'); }
        } catch (error) { /* storage is off */ }
        if (!manual.open) {
            unmark();
            var button = manual.querySelector('[data-manual-mark]');
            if (button) { button.setAttribute('aria-pressed', 'false'); }
        }
    }, true);

    document.addEventListener('click', function (e) {
        if (!manual) { return; }
        if (closest(e.target, '[data-manual-open]')) {
            manual.open = true;
            manual.scrollIntoView({ behavior: 'smooth', block: 'start' });
            return;
        }

        var button = closest(e.target, '[data-manual-mark]');
        if (button) {
            var on = button.getAttribute('aria-pressed') !== 'true';
            button.setAttribute('aria-pressed', String(on));
            unmark();
            if (!on) { return; }
            var number = 0;
            manual.querySelectorAll('.sa-manual-steps > li').forEach(function (step) {
                if (step.hidden) { return; }
                number++;
                var target = manualTarget(step);
                var part = target && visiblePart(target);
                if (!part) { return; }
                var badge = document.createElement('span');
                badge.className = 'sa-manual-badge';
                badge.setAttribute('aria-hidden', 'true');
                badge.textContent = number;
                document.body.appendChild(badge);
                part.classList.add('sa-manual-target');
                marks.push({ badge: badge, target: part });
            });
            placeMarks();
            if (marks.length) { marks[0].target.scrollIntoView({ behavior: 'smooth', block: 'center' }); }
            return;
        }

        var step = closest(e.target, '[data-manual-step]');
        var target = step && manual.contains(step) && manualTarget(step);
        var part = target && visiblePart(target);
        if (part) {
            part.scrollIntoView({ behavior: 'smooth', block: 'center' });
            part.classList.remove('sa-manual-flash');
            void part.offsetWidth; // starts the animation again
            part.classList.add('sa-manual-flash');
        }
    });

    window.addEventListener('scroll', placeMarksLater, true);
    window.addEventListener('resize', placeMarksLater);

    function start() {
        document.querySelectorAll('[data-sa-tree]').forEach(refreshTree);
        refreshManual();
    }

    // At once, not on DOMContentLoaded: a manual that the admin closed must not show open first.
    start();
    var pending = false;
    new MutationObserver(function () {
        if (pending || drag) { return; }
        pending = true;
        requestAnimationFrame(function () { pending = false; refreshManual(); });
    }).observe(document.documentElement, { childList: true, subtree: true });

    function onReady(fn) {
        if (document.readyState !== 'loading') { fn(); } else { document.addEventListener('DOMContentLoaded', fn); }
    }

    onReady(function () {
        document.querySelectorAll('[data-icon-input]').forEach(updateIconPreview);
    });
})();
