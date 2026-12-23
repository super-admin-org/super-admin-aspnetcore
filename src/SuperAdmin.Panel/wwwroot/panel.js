/* SuperAdmin.Panel: lists. No inline scripts, so a strict CSP works. Handlers are delegated from document. */
(function () {
    'use strict';

    var bootstrap = window.bootstrap;

    function closest(target, selector) { return target && target.closest ? target.closest(selector) : null; }
    // The buttons beside the page title belong to the list, but stand outside of it.
    function gridOf(element) {
        return closest(element, '[data-sa-grid]') || (closest(element, '[data-sa-action]') ? document.querySelector('[data-sa-grid]') : null);
    }
    // A row of a list, or a row of a tree or a detail page.
    function rowOf(element) { return closest(element, 'tr[data-id]') || closest(element, '[data-sa-row][data-id]'); }
    function each(list, fn) { Array.prototype.forEach.call(list, fn); }
    function make(tag, className, text) {
        var element = document.createElement(tag);
        if (className) { element.className = className; }
        if (text !== undefined) { element.textContent = text; }
        return element;
    }

    /* Messages. */
    function toast(message, isProblem) {
        var stack = document.querySelector('.sa-toasts');
        if (!stack) {
            stack = make('div', 'sa-toasts');
            stack.setAttribute('aria-live', 'polite');
            document.body.appendChild(stack);
        }
        var box = make('div', 'toast text-bg-' + (isProblem ? 'danger' : 'success') + ' border-0 mb-2');
        box.setAttribute('role', isProblem ? 'alert' : 'status');
        box.appendChild(make('div', 'toast-body', message));
        stack.appendChild(box);
        box.addEventListener('hidden.bs.toast', function () { box.remove(); });
        new bootstrap.Toast(box, { delay: isProblem ? 8000 : 2500 }).show();
    }

    // A dialog that is made for one use. Returns its parts.
    function dialog(title, size) {
        var modal = make('div', 'modal fade');
        modal.tabIndex = -1;
        modal.setAttribute('aria-label', title);
        var frame = make('div', 'modal-dialog modal-dialog-scrollable' + (size ? ' modal-' + size : ''));
        var content = make('form', 'modal-content');
        content.noValidate = true;
        var head = make('div', 'modal-header');
        head.appendChild(make('h2', 'modal-title h5', title));
        var close = make('button', 'btn-close');
        close.type = 'button';
        close.setAttribute('data-bs-dismiss', 'modal');
        close.setAttribute('aria-label', 'Close');
        head.appendChild(close);
        var body = make('div', 'modal-body');
        var foot = make('div', 'modal-footer');
        content.append(head, body, foot);
        frame.appendChild(content);
        modal.appendChild(frame);
        document.body.appendChild(modal);
        modal.addEventListener('hidden.bs.modal', function () { modal.remove(); });
        var shown = new bootstrap.Modal(modal);
        return { modal: modal, form: content, body: body, foot: foot, show: function () { shown.show(); }, hide: function () { shown.hide(); } };
    }

    function button(text, look, isSubmit) {
        var element = make('button', 'btn btn-sm ' + look, text);
        element.type = isSubmit ? 'submit' : 'button';
        return element;
    }

    /* Requests. Every change is a POST with the page's token. The answer is JSON. */
    function send(grid, path, values) {
        var data = new URLSearchParams();
        data.append(grid.dataset.tokenName, grid.dataset.token);
        values.forEach(function (pair) { data.append(pair[0], pair[1]); });
        return fetch(grid.dataset.url + path, {
            method: 'POST',
            body: data,
            headers: { 'Accept': 'application/json', 'X-Requested-With': 'XMLHttpRequest' },
            credentials: 'same-origin'
        }).then(function (response) {
            if (response.status === 401) { window.location.reload(); return new Promise(function () { }); }
            return response.json().catch(function () { return {}; }).then(function (answer) {
                if (response.ok) { return answer; }
                var error = new Error(answer.message || (response.status === 403 ? 'You are not allowed to do this.' : 'Something went wrong. Try again.'));
                error.problems = answer.problems;
                throw error;
            });
        }, function () { throw new Error('The server did not answer. Check your connection and try again.'); });
    }

    function finish(answer) {
        function go() { if (answer.url) { window.location.href = answer.url; } else { window.location.reload(); } }
        if (!answer.dialog) { go(); return; }
        var box = dialog('Done');
        box.body.appendChild(make('p', 'm-0', answer.dialog));
        var ok = button('OK', 'btn-primary');
        ok.setAttribute('data-bs-dismiss', 'modal');
        box.foot.appendChild(ok);
        box.modal.addEventListener('hidden.bs.modal', go);
        box.show();
    }

    function fail(error) { toast(error.message, true); }

    /* Checked rows. */
    function picked(grid) {
        return Array.prototype.map.call(grid.querySelectorAll('[data-sa-pick]:checked'), function (box) { return rowOf(box).dataset.id; });
    }

    function showPicked(grid) {
        var boxes = grid.querySelectorAll('[data-sa-pick]');
        var count = 0;
        each(boxes, function (box) {
            rowOf(box).classList.toggle('sa-picked', box.checked);
            if (box.checked) { count++; }
        });
        var all = grid.querySelector('[data-sa-pick-all]');
        if (all) {
            all.checked = count > 0 && count === boxes.length;
            all.indeterminate = count > 0 && count < boxes.length;
        }
        var bar = grid.querySelector('[data-sa-picked]');
        bar.hidden = count === 0;
        bar.querySelector('[data-sa-count]').textContent = count + ' selected';
    }

    document.addEventListener('change', function (e) {
        var grid = gridOf(e.target);
        if (!grid) { return; }
        if (e.target.matches('[data-sa-pick-all]')) {
            each(grid.querySelectorAll('[data-sa-pick]'), function (box) { box.checked = e.target.checked; });
            showPicked(grid);
        } else if (e.target.matches('[data-sa-pick]')) {
            showPicked(grid);
        } else if (e.target.matches('[data-sa-select]')) {
            saveCell(e.target, [e.target.value]).catch(function (error) { e.target.value = e.target.dataset.saSelect; fail(error); });
        }
    });

    // A button may ask its own question, and name the page to go to once the row is gone.
    function remove(grid, ids, trigger) {
        var question = (trigger && trigger.dataset.saQuestion) || (ids.length === 1 ? 'Delete this row?' : 'Delete these ' + ids.length + ' rows?');
        var next = trigger && trigger.dataset.saNext;
        if (window.confirm(question)) {
            send(grid, '/delete', ids.map(function (id) { return ['ids', id]; }))
                .then(function (answer) { if (next && !answer.url) { answer.url = next; } finish(answer); })
                .catch(fail);
        }
    }

    /* Actions: a question, a form, or neither. */
    function act(trigger) {
        var grid = gridOf(trigger);
        var key = trigger.dataset.saAction;
        var row = rowOf(trigger);
        var ids = row ? [row.dataset.id] : trigger.hasAttribute('data-sa-batch') ? picked(grid) : [];
        var rows = ids.map(function (id) { return ['ids', id]; });
        var template = grid.querySelector('[data-sa-action-form="' + key + '"]');
        var path = '/actions/' + key;
        if (!template.content.querySelector('[data-sa-field]')) {
            if (template.dataset.question && !window.confirm(template.dataset.question)) { return; }
            trigger.disabled = true;
            send(grid, path, rows).then(finish).catch(fail).finally(function () { trigger.disabled = false; });
            return;
        }

        var box = dialog(template.dataset.title);
        box.body.appendChild(template.content.cloneNode(true));
        var run = button(template.dataset.title, template.dataset.danger ? 'btn-danger' : 'btn-primary', true);
        var cancel = button('Cancel', 'btn-secondary');
        cancel.setAttribute('data-bs-dismiss', 'modal');
        box.foot.append(cancel, run);
        box.form.addEventListener('submit', function (e) {
            e.preventDefault();
            run.disabled = true;
            var values = rows.concat(Array.from(new FormData(box.form).entries()));
            send(grid, path, values).then(function (answer) { box.hide(); finish(answer); }).catch(function (error) {
                if (error.problems) { showProblems(box.body, error.problems); } else { fail(error); }
            }).finally(function () { run.disabled = false; });
        });
        box.modal.addEventListener('shown.bs.modal', function () {
            var first = box.body.querySelector('input, select, textarea');
            if (first) { first.focus(); }
        });
        box.show();
    }

    function showProblems(body, problems) {
        var first = null;
        each(body.querySelectorAll('[data-sa-field]'), function (field) {
            var problem = problems[field.dataset.saField];
            var input = field.querySelector('input, select, textarea');
            input.classList.toggle('is-invalid', !!problem);
            field.querySelector('[data-sa-problem]').textContent = problem || '';
            field.querySelector('[data-sa-problem]').classList.toggle('d-block', !!problem);
            if (problem && !first) { first = input; }
        });
        if (first) { first.focus(); }
        if (problems['']) { toast(problems[''], true); }
    }

    /* Changing a value in its cell. */
    function saveCell(element, values, field) {
        var grid = gridOf(element);
        var row = rowOf(element);
        var column = closest(element, 'td').dataset.column;
        var pairs = [['ids', row.dataset.id], ['column', column]].concat(values.map(function (value) { return ['value', value]; }));
        if (field) { pairs.push(['field', field]); }
        return send(grid, '/inline', pairs).then(function (answer) {
            if (answer.reload) { window.location.reload(); return; }
            each(row.children, function (cell) {
                if (cell.dataset.column && answer.cells[cell.dataset.column] !== undefined) { cell.innerHTML = answer.cells[cell.dataset.column]; }
            });
            fillSelects(grid, row);
            toast(answer.message);
        });
    }

    function optionsOf(grid, column) {
        if (!grid.saOptions) { grid.saOptions = JSON.parse(grid.dataset.options || '{}'); }
        return grid.saOptions[column] || [];
    }

    function fillSelects(grid, within) {
        each(within.querySelectorAll('[data-sa-select]'), function (select) {
            var current = select.dataset.saSelect;
            var label = select.options[0].textContent;
            var options = optionsOf(grid, closest(select, 'td').dataset.column);
            select.textContent = '';
            // A value that is not among the choices any more stays, so opening the page changes nothing.
            if (!options.some(function (o) { return o[0] === current; })) { options = [[current, label]].concat(options); }
            options.forEach(function (o) { select.add(new Option(o[1], o[0], false, o[0] === current)); });
        });
    }

    function openEditor(shown) {
        var cell = closest(shown, 'td');
        var grid = gridOf(shown);
        var kind = shown.dataset.saEdit;
        var value = shown.dataset.value;
        var form = make('form', 'sa-cell-form');
        var before = Array.from(cell.childNodes);
        var problem = make('div', 'invalid-feedback');
        var input = null;
        if (kind === 'radio' || kind === 'checkbox') {
            var chosen = kind === 'checkbox' ? JSON.parse(value || '[]') : [value];
            var choices = make('div', 'sa-cell-choices');
            optionsOf(grid, cell.dataset.column).forEach(function (option) {
                var label = make('label', 'form-check');
                var box = make('input', 'form-check-input');
                box.type = kind;
                box.name = 'value';
                box.value = option[0];
                box.checked = chosen.indexOf(option[0]) >= 0;
                label.append(box, ' ', make('span', 'form-check-label', option[1] || 'None'));
                choices.appendChild(label);
                if (!input || box.checked) { input = box; }
            });
            form.appendChild(choices);
        } else {
            input = make(kind === 'textarea' ? 'textarea' : 'input', 'form-control form-control-sm');
            if (kind === 'textarea') { input.rows = 4; } else { input.type = shown.dataset.type; }
            if (shown.dataset.type === 'number') { input.step = 'any'; }
            input.name = 'value';
            input.value = value;
            input.setAttribute('aria-label', shown.getAttribute('aria-label'));
            form.appendChild(input);
        }

        var save = button('Save', 'btn-primary', true);
        var cancel = button('Cancel', 'btn-secondary');
        form.append(save, cancel, problem);
        cell.textContent = '';
        cell.appendChild(form);
        if (input) { input.focus(); if (input.select) { input.select(); } }
        // Once the fixed columns have their new places, so that they don't cover the form.
        window.requestAnimationFrame(function () { window.requestAnimationFrame(function () { showCell(cell); }); });

        function close() {
            cell.textContent = '';
            before.forEach(function (node) { cell.appendChild(node); });
            var again = cell.querySelector('[data-sa-edit]');
            if (again) { again.focus(); }
        }
        cancel.addEventListener('click', close);
        form.addEventListener('keydown', function (e) {
            if (e.key === 'Escape') { e.stopPropagation(); close(); }
            if (e.key === 'Enter' && (e.ctrlKey || e.metaKey)) { e.preventDefault(); form.requestSubmit(); }
        });
        form.addEventListener('submit', function (e) {
            e.preventDefault();
            var values = new FormData(form).getAll('value');
            save.disabled = true;
            saveCell(form, values.length ? values : ['']).catch(function (error) {
                save.disabled = false;
                problem.textContent = error.message;
                problem.classList.add('d-block');
                if (input) { input.classList.add('is-invalid'); input.focus(); }
            });
        });
    }

    /* The parts of a cell that open. */
    function openTemplate(trigger) {
        var content = trigger.nextElementSibling.content.cloneNode(true);
        if (trigger.hasAttribute('data-sa-modal')) {
            var box = dialog(trigger.dataset.title, 'lg');
            box.body.appendChild(content);
            box.foot.remove();
            box.show();
            return;
        }

        var row = rowOf(trigger);
        var isOpen = trigger.getAttribute('aria-expanded') === 'true';
        closeExpanded(row);
        if (isOpen) { return; }
        var below = make('tr', 'sa-grid-expanded');
        var cell = make('td');
        cell.colSpan = row.children.length;
        var inner = make('div', 'sa-grid-expanded-content');
        inner.appendChild(content);
        cell.appendChild(inner);
        below.appendChild(cell);
        row.after(below);
        trigger.setAttribute('aria-expanded', 'true');
    }

    function closeExpanded(row) {
        var below = row.nextElementSibling;
        if (below && below.classList.contains('sa-grid-expanded')) { below.remove(); }
        each(row.querySelectorAll('[data-sa-expand]'), function (button) { button.setAttribute('aria-expanded', 'false'); });
    }

    function copy(text) {
        if (navigator.clipboard && window.isSecureContext) { return navigator.clipboard.writeText(text); }
        var area = make('textarea');
        area.value = text;
        area.style.position = 'fixed';
        document.body.appendChild(area);
        area.select();
        var ok = document.execCommand('copy');
        area.remove();
        return ok ? Promise.resolve() : Promise.reject(new Error('The browser did not allow copying.'));
    }

    document.addEventListener('click', function (e) {
        var grid = gridOf(e.target);
        if (!grid) { return; }
        var hit = function (selector) { return closest(e.target, selector); };
        var element;
        if ((element = hit('[data-sa-action]'))) { act(element); }
        else if ((element = hit('[data-sa-delete]'))) { remove(grid, [rowOf(element).dataset.id], element); }
        else if (hit('[data-sa-delete-picked]')) { remove(grid, picked(grid)); }
        else if ((element = hit('[data-sa-export]'))) {
            var url = grid.dataset.export;
            var ids = picked(grid).map(function (id) { return 'ids=' + encodeURIComponent(id); });
            window.location.href = url + (url.indexOf('?') < 0 ? '?' : '&') + ['format=' + element.dataset.saExport].concat(ids).join('&');
        }
        else if (hit('[data-sa-save-order]')) { saveOrder(grid); }
        else if ((element = hit('[data-sa-edit]'))) { if (!hit('a, button')) { openEditor(element); } }
        else if ((element = hit('[data-sa-switch]'))) {
            var on = element.getAttribute('aria-checked') !== 'true';
            element.setAttribute('aria-busy', 'true');
            saveCell(element, [String(on)], element.dataset.saSwitch).catch(fail).finally(function () { element.removeAttribute('aria-busy'); });
        }
        else if ((element = hit('[data-sa-move]'))) { saveCell(element, [element.dataset.saMove]).catch(fail); }
        else if ((element = hit('[data-sa-copy]'))) { copy(element.dataset.saCopy).then(function () { toast('Copied.'); }).catch(fail); }
        else if ((element = hit('[data-sa-secret]'))) { element.nextElementSibling.hidden = false; element.remove(); }
        else if ((element = hit('[data-sa-expand], [data-sa-modal]'))) { openTemplate(element); }
        else if ((element = hit('[data-sa-image]'))) {
            e.preventDefault();
            var box = dialog('Image', 'lg');
            var image = make('img', 'sa-image-large');
            image.src = element.href;
            image.alt = '';
            box.body.appendChild(image);
            box.foot.remove();
            box.show();
        }
    });

    document.addEventListener('dblclick', function (e) {
        var grid = gridOf(e.target);
        var row = rowOf(e.target);
        if (grid && row && grid.dataset.doubleClick && row.dataset.open && !closest(e.target, 'a, button, input, select, textarea, form, label, [data-sa-edit]')) {
            window.location.href = row.dataset.open;
        }
    });

    /* Order of the rows: drag by the handle with mouse, pen or touch, or use the arrow keys on it. */
    var drag = null;

    function orderOf(body) { return Array.prototype.map.call(body.querySelectorAll('tr[data-id]'), function (row) { return row.dataset.id; }); }

    function showOrder(grid) {
        var save = grid.querySelector('[data-sa-save-order]');
        if (!save) { return; }
        var order = orderOf(grid.querySelector('[data-sa-rows]')).join('\n');
        if (grid.saOrder === undefined) { grid.saOrder = order; }
        save.disabled = order === grid.saOrder;
        grid.querySelector('[data-sa-order-status]').textContent = save.disabled ? '' : 'The new order is not saved yet.';
    }

    function saveOrder(grid) {
        var ids = orderOf(grid.querySelector('[data-sa-rows]'));
        send(grid, '/order', ids.map(function (id) { return ['ids', id]; })).then(function (answer) {
            grid.saOrder = ids.join('\n');
            finish(answer);
        }).catch(fail);
    }

    document.addEventListener('pointerdown', function (e) {
        var handle = closest(e.target, '[data-sa-drag]');
        if (!handle || e.button !== 0) { return; }
        var row = rowOf(handle);
        e.preventDefault();
        handle.focus();
        closeExpanded(row);
        drag = { row: row, body: row.parentElement, next: row.nextElementSibling, pointer: e.pointerId };
        row.classList.add('sa-row-dragging');
        document.body.classList.add('sa-tree-active');
    });

    document.addEventListener('pointermove', function (e) {
        if (!drag || e.pointerId !== drag.pointer) { return; }
        var rows = Array.prototype.filter.call(drag.body.children, function (row) { return row !== drag.row && row.dataset.id; });
        var before = rows.find(function (row) {
            var rect = row.getBoundingClientRect();
            return e.clientY < rect.top + rect.height / 2;
        }) || null;
        if (before ? drag.row.nextElementSibling !== before : drag.body.lastElementChild !== drag.row) { drag.body.insertBefore(drag.row, before); }
        var scroll = closest(drag.body, '[data-sa-scroll]');
        var step = e.clientY < 70 ? -12 : e.clientY > window.innerHeight - 60 ? 12 : 0;
        if (step) { window.scrollBy(0, step); scroll.scrollBy(0, step); }
    });

    function drop(e) {
        if (!drag || (e.pointerId !== undefined && e.pointerId !== drag.pointer)) { return; }
        var done = drag;
        drag = null;
        if (e.type !== 'pointerup') { done.body.insertBefore(done.row, done.next); }
        done.row.classList.remove('sa-row-dragging');
        document.body.classList.remove('sa-tree-active');
        done.row.querySelector('[data-sa-drag]').focus();
        showOrder(gridOf(done.row));
    }

    document.addEventListener('pointerup', drop);
    document.addEventListener('pointercancel', drop);

    /* Keys. */
    document.addEventListener('keydown', function (e) {
        if (drag && e.key === 'Escape') { drop(e); return; }
        var handle = closest(e.target, '[data-sa-drag]');
        if (handle && !drag && (e.key === 'ArrowUp' || e.key === 'ArrowDown')) {
            e.preventDefault();
            var row = rowOf(handle);
            each(row.parentElement.querySelectorAll('tr[data-id]'), closeExpanded);
            var other = e.key === 'ArrowUp' ? row.previousElementSibling : row.nextElementSibling;
            if (other) { if (e.key === 'ArrowUp') { other.before(row); } else { other.after(row); } }
            handle.focus();
            showOrder(gridOf(row));
            return;
        }

        if ((e.key === 'Enter' || e.key === ' ') && e.target.matches && e.target.matches('[data-sa-edit]')) {
            e.preventDefault();
            openEditor(e.target);
            return;
        }

        var grid = document.querySelector('[data-sa-grid][data-hot-keys="1"]');
        if (!grid || e.ctrlKey || e.metaKey || e.altKey || handle || closest(e.target, 'input, select, textarea, [contenteditable], .modal, .dropdown-menu')) { return; }
        var link = null;
        if (e.key === 's') {
            var search = grid.querySelector('[data-sa-search]');
            if (search) { e.preventDefault(); search.focus(); search.select(); }
        } else if (e.key === 'f') {
            var filters = grid.querySelector('[data-sa-filters]');
            if (filters) { filters.click(); }
        } else if (e.key === 'r') {
            window.location.reload();
        } else if (e.key === 'c') {
            link = document.querySelector('[data-sa-new]');
        } else if (e.key === 'ArrowLeft') {
            link = grid.querySelector('.page-item:not(.disabled) > [rel="prev"]');
        } else if (e.key === 'ArrowRight') {
            link = grid.querySelector('.page-item:not(.disabled) > [rel="next"]');
        }
        if (link) { window.location.href = link.href; }
    });

    /* Scrolls the list sideways until the cell is clear of the fixed columns. */
    function showCell(cell) {
        var wrap = closest(cell, 'table').parentElement;
        var left = 0;
        var right = 0;
        each(cell.parentElement.cells, function (other) {
            if (other === cell || !other.classList.contains('sa-fixed')) { return; }
            if (other.style.right) { right += other.offsetWidth; } else { left += other.offsetWidth; }
        });
        var box = wrap.getBoundingClientRect();
        var at = cell.getBoundingClientRect();
        if (at.right > box.right - right) { wrap.scrollLeft += at.right - (box.right - right); at = cell.getBoundingClientRect(); }
        if (at.left < box.left + left) { wrap.scrollLeft -= box.left + left - at.left; }
    }

    /* Columns that stay in view: each sticks beside the ones before it. */
    function fixColumns(grid) {
        var first = Number(grid.dataset.fixFirst);
        var last = Number(grid.dataset.fixLast);
        if (!first && !last) { return; }
        var table = grid.querySelector('.sa-grid-table');
        var head = Array.from(table.tHead.rows[0].cells);
        var narrow = head.filter(function (cell) { return cell.classList.contains('sa-grid-narrow'); }).length;
        first = first ? Math.min(first + narrow, head.length) : 0;
        var widths = head.map(function (cell) { return cell.getBoundingClientRect().width; });
        // On a narrow screen the fixed columns would cover the others.
        var fixed = widths.reduce(function (sum, width, i) { return i < first || i >= head.length - last ? sum + width : sum; }, 0);
        var isOn = fixed < table.parentElement.clientWidth * 0.7;
        each(table.querySelectorAll('tr'), function (row) {
            if (row.cells.length !== head.length) { return; }
            var left = 0;
            var right = 0;
            each(row.cells, function (cell, i) {
                var isFirst = isOn && i < first;
                cell.classList.toggle('sa-fixed', isFirst || (isOn && i >= head.length - last));
                cell.style.left = isFirst ? left + 'px' : '';
                left += widths[i];
            });
            for (var i = head.length - 1; i >= 0; i--) {
                row.cells[i].style.right = isOn && i >= head.length - last ? right + 'px' : '';
                right += widths[i];
            }
        });
    }

    window.addEventListener('beforeunload', function (e) {
        each(document.querySelectorAll('[data-sa-save-order]'), function (save) {
            var grid = gridOf(save);
            if (!save.disabled && grid.saOrder !== orderOf(grid.querySelector('[data-sa-rows]')).join('\n')) { e.preventDefault(); }
        });
    });

    each(document.querySelectorAll('[data-sa-grid]'), function (grid) {
        // A tree or a detail page holds a grid only for its delete buttons.
        var table = grid.querySelector('.sa-grid-table');
        if (!table) { return; }
        fillSelects(grid, grid);
        showOrder(grid);
        if (grid.querySelector('[data-sa-pick]')) { showPicked(grid); }
        fixColumns(grid);
        // The widths change with the window, and when a cell opens to change its value.
        var sizes = new ResizeObserver(function () { window.requestAnimationFrame(function () { fixColumns(grid); }); });
        sizes.observe(table.parentElement);
        each(table.tHead.rows[0].cells, function (cell) { sizes.observe(cell); });
        each(grid.querySelectorAll('[data-bs-toggle="tooltip"]'), function (element) { new bootstrap.Tooltip(element); });
    });
})();

/* SuperAdmin.Panel: forms. Inputs that show for a value, rows and lists, tags, list boxes, stars, sliders and icons. */
(function () {
    'use strict';

    var counter = 0;

    function each(list, fn) { Array.prototype.forEach.call(list, fn); }
    function inForm(element) { return element && element.closest ? element.closest('[data-sa-form]') : null; }

    // The value of an input as the server compares it with the value of When.
    function valueOf(form, name) {
        var value = '';
        each(form.querySelectorAll('[name="' + CSS.escape(name) + '"]'), function (input) {
            if (input.type === 'radio') {
                if (input.checked) { value = input.value; }
            } else if (input.type === 'checkbox') {
                value = input.checked ? 'true' : 'false';
            } else {
                value = input.value;
            }
        });
        return value;
    }

    function showWhen(form) {
        each(form.querySelectorAll('[data-sa-when]'), function (block) {
            var shown = valueOf(form, block.getAttribute('data-sa-when')) === block.getAttribute('data-sa-value');
            // A disabled fieldset sends nothing, and the browser does not check what it holds.
            block.hidden = !shown;
            block.disabled = !shown;
        });
    }

    function addTag(box, text) {
        text = (text || '').trim();
        var name = box.getAttribute('data-sa-tags');
        var known = Array.prototype.map.call(box.querySelectorAll('input[type="hidden"]'), function (input) { return input.value; });
        if (!text || known.indexOf(text) >= 0) { return; }
        var tag = document.createElement('span');
        tag.className = 'sa-tag badge text-bg-secondary';
        tag.setAttribute('data-sa-item', '');
        tag.appendChild(document.createTextNode(text));
        var hidden = document.createElement('input');
        hidden.type = 'hidden';
        hidden.name = name;
        hidden.value = text;
        tag.appendChild(hidden);
        var remove = document.createElement('button');
        remove.type = 'button';
        remove.className = 'btn-close btn-close-white';
        remove.setAttribute('data-sa-item-remove', '');
        remove.setAttribute('aria-label', 'Remove ' + text);
        tag.appendChild(remove);
        box.insertBefore(tag, box.querySelector('.sa-tag-input'));
    }

    function move(box, toChosen) {
        var from = box.querySelector(toChosen ? '[data-sa-from]' : '[data-sa-to]');
        var to = box.querySelector(toChosen ? '[data-sa-to]' : '[data-sa-from]');
        each(Array.prototype.slice.call(from.selectedOptions), function (option) {
            option.selected = false;
            to.appendChild(option);
        });
    }

    document.addEventListener('click', function (e) {
        var form = inForm(e.target);
        if (!form) { return; }
        var add = e.target.closest('[data-sa-item-add]');
        if (add) {
            var list = add.closest('[data-sa-list]');
            var template = list.querySelector(':scope > template');
            var token = 'n' + Date.now().toString(36) + (counter++);
            list.querySelector('[data-sa-items]').insertAdjacentHTML('beforeend', template.innerHTML.split('__row__').join(token));
            var added = list.querySelector('[data-sa-items]').lastElementChild;
            var first = added && added.querySelector('input:not([type="hidden"]), select, textarea');
            if (first) { first.focus(); }
            showWhen(form);
            return;
        }

        var remove = e.target.closest('[data-sa-item-remove]');
        if (remove) {
            remove.closest('[data-sa-item]').remove();
            return;
        }

        var mover = e.target.closest('[data-sa-move]');
        if (mover) {
            move(mover.closest('[data-sa-listbox]'), mover.getAttribute('data-sa-move') === 'to');
            return;
        }

        var clear = e.target.closest('[data-sa-rate-clear]');
        if (clear) {
            each(clear.previousElementSibling.querySelectorAll('input'), function (input) { input.checked = false; });
        }
    });

    document.addEventListener('dblclick', function (e) {
        var option = e.target.closest && e.target.closest('[data-sa-listbox] option');
        if (option && inForm(option)) {
            option.selected = true;
            move(option.closest('[data-sa-listbox]'), !!option.closest('[data-sa-from]'));
        }
    });

    document.addEventListener('keydown', function (e) {
        var input = e.target;
        if (!input.classList || !input.classList.contains('sa-tag-input')) { return; }
        var box = input.closest('[data-sa-tags]');
        if (e.key === 'Enter' || e.key === ',') {
            e.preventDefault();
            addTag(box, input.value);
            input.value = '';
        } else if (e.key === 'Backspace' && !input.value) {
            var tags = box.querySelectorAll('.sa-tag');
            if (tags.length) { tags[tags.length - 1].remove(); }
        }
    });

    document.addEventListener('focusout', function (e) {
        var input = e.target;
        if (input.classList && input.classList.contains('sa-tag-input') && input.value) {
            addTag(input.closest('[data-sa-tags]'), input.value);
            input.value = '';
        }
    });

    document.addEventListener('input', function (e) {
        var input = e.target;
        if (!inForm(input)) { return; }
        if (input.hasAttribute('data-sa-slider')) {
            var output = input.parentElement.querySelector('output');
            if (output) { output.textContent = input.value; }
        }

        if (input.hasAttribute('data-sa-icon')) {
            var preview = input.parentElement.querySelector('[data-sa-icon-preview]');
            if (preview) { preview.className = input.value; }
        }
    });

    document.addEventListener('change', function (e) {
        var form = inForm(e.target);
        if (form && e.target.name) { showWhen(form); }
    });

    document.addEventListener('submit', function (e) {
        var form = e.target;
        if (!form.hasAttribute || !form.hasAttribute('data-sa-form')) { return; }
        // A form page may ask first. The button that sent the form may skip it, like Back in steps.
        var sender = e.submitter;
        if (form.dataset.saConfirm && !(sender && sender.hasAttribute('data-sa-no-confirm')) && !window.confirm(form.dataset.saConfirm)) {
            e.preventDefault();
            return;
        }
        each(form.querySelectorAll('.sa-tag-input'), function (input) {
            addTag(input.closest('[data-sa-tags]'), input.value);
            input.value = '';
        });
        // A list box sends its chosen side, so every option there must be selected.
        each(form.querySelectorAll('[data-sa-to] option'), function (option) { option.selected = true; });
        // After the browser has read the button that sent the form, so a second click does not save twice.
        window.setTimeout(function () {
            each(form.querySelectorAll('button[type="submit"]'), function (button) { button.disabled = true; });
        }, 0);
    });

    each(document.querySelectorAll('[data-sa-form]'), function (form) {
        showWhen(form);
        var problem = form.querySelector('.is-invalid');
        if (problem && problem.focus) {
            problem.scrollIntoView({ block: 'center' });
            problem.focus({ preventScroll: true });
        }
    });
})();
