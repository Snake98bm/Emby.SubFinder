define([], function () {
    'use strict';

    // SubFinder's settings page. The server sends the tabs, each setting's label, description, limits and when it shows
    // (GET SubFinder/Page), so this script only draws them; saving sends every setting back as text (POST SubFinder/Settings).

    function api() { return globalThis.ApiClient || window.ApiClient; }

    function getJson(path, query) { return api().getJSON(api().getUrl(path, query)); }

    function postJson(path, body) {
        return api().ajax({ type: 'POST', url: api().getUrl(path), data: JSON.stringify(body || {}), contentType: 'application/json', dataType: 'json' });
    }

    // Emby rejects with a fetch Response, an Error or a string; turn any of them into a message.
    function errorText(err) {
        if (err && typeof err.text === 'function') {
            return err.text().then(function (t) { return t || (err.status + ' ' + (err.statusText || '')); }, function () { return String(err.status || err); });
        }
        return Promise.resolve(err && err.message ? err.message : String(err));
    }

    function h(tag, attrs, children) {
        var e = document.createElement(tag);
        if (attrs) Object.keys(attrs).forEach(function (k) {
            var v = attrs[k];
            if (v == null || v === false) return;
            if (k === 'text') e.textContent = v;
            else if (k === 'class') e.className = v;
            else if (k === 'value') e.value = v;
            else if (k === 'checked') e.checked = !!v;
            else if (k.slice(0, 2) === 'on') e.addEventListener(k.slice(2), v);
            else e.setAttribute(k, v === true ? '' : v);
        });
        (children || []).forEach(function (c) { if (c != null) e.appendChild(typeof c === 'string' ? document.createTextNode(c) : c); });
        return e;
    }

    function splitList(text) {
        return (text || '').split(',').map(function (s) { return s.trim(); }).filter(function (s) { return s; });
    }

    var STATE_CLASS = { Succeeded: 'ok', Failed: 'err', Warning: 'warn', InProgress: 'busy', Unavailable: 'warn', Unknown: 'warn' };

    return function (view) {
        var page = null;        // what GET SubFinder/Page returned
        var values = {};        // setting name -> value text, as it will be saved
        var fields = {};        // setting name -> FieldDto
        var rows = {};          // setting name -> the element to show or hide
        var redraw = {};        // setting name -> function that refreshes its control from values
        var savedSecrets = [];  // secret settings that have a saved value (never sent to the page)
        var loaded = false;
        var pollTimer = null;
        // Set while the page is hidden: no status polling then, and a reply still on its way doesn't start it again.
        var hidden = false;

        function el(id) { return view.querySelector('#' + id); }

        function setSaveStatus(text) {
            el('srSaveStatus').textContent = text || '';
            el('srSaveStatusTop').textContent = text || '';
        }

        function setValue(name, value) {
            values[name] = value;
            setSaveStatus('Unsaved changes — click Save.');
            applyConditions();
        }

        function showStatus(box, status) {
            if (!box) return;
            box.className = 'sr-status ' + (STATE_CLASS[status && status.State] || '');
            box.textContent = '';
            if (!status || !status.Text) return;
            if (status.Caption) box.appendChild(h('b', { text: status.Caption }));
            box.appendChild(document.createTextNode(status.Text));
        }

        // Fetches one of the lists (Successes, Errors) and draws it. While the answer is on its way the tab says so, and
        // an error while drawing is shown: without that, a slow or broken answer looks like an empty list.
        function loadList(status, caption, path, query, draw, couldnt) {
            showStatus(status, { Caption: caption, Text: 'Loading…', State: 'InProgress' });
            getJson(path, query).then(function (r) {
                try {
                    draw(r || {});
                } catch (e) {
                    showStatus(status, { Caption: caption, Text: 'Couldn\'t show the list: ' + (e && e.message ? e.message : String(e)), State: 'Failed' });
                }
            }, function (err) {
                errorText(err).then(function (t) { showStatus(status, { Caption: caption, Text: couldnt + t, State: 'Failed' }); });
            });
        }

        // ---------------------------------------------------------------- counts above the tabs

        var countsTimer = null;

        function countTile(label, value, note, tab, cls) {
            var parts = [
                h('span', { class: 'sr-count-num', text: value == null ? '–' : Number(value).toLocaleString() }),
                h('span', { class: 'sr-count-label', text: label }),
                note ? h('span', { class: 'sr-count-note', text: note }) : null
            ];
            return tab
                ? h('button', { type: 'button', class: 'sr-count' + (cls ? ' ' + cls : ''), title: 'Open the ' + tab + ' tab', onclick: function () { showTab(tab); } }, parts)
                : h('div', { class: 'sr-count' + (cls ? ' ' + cls : '') }, parts);
        }

        function showCounts(c) {
            var box = el('srCounts');
            if (!box || !c) return;
            box.innerHTML = '';
            box.appendChild(countTile('Still need subtitles', c.StillNeeded, c.StillNeededNote, null));
            box.appendChild(countTile('Subtitles found', c.Found, null, 'Successes'));
            box.appendChild(countTile('Errors', c.Errors, null, 'Errors', c.Errors > 0 ? 'err' : ''));
            if (c.Problem) box.appendChild(h('div', { class: 'sr-count-note', text: c.Problem }));
        }

        // While "Still needed" is being counted, looks again every few seconds.
        function refreshCounts() {
            clearTimeout(countsTimer);
            if (hidden) return;
            getJson('SubFinder/Counts').then(function (c) {
                showCounts(c);
                if (c && c.Counting && !hidden) countsTimer = setTimeout(refreshCounts, 3000);
            }, function () { });
        }

        // ---------------------------------------------------------------- tabs

        function showTab(id) {
            view.querySelectorAll('.sr-tab').forEach(function (b) { b.setAttribute('aria-selected', b.getAttribute('data-tab') === id ? 'true' : 'false'); });
            view.querySelectorAll('.sr-panel').forEach(function (p) { p.classList.toggle('sr-active', p.getAttribute('data-panel') === id); });
            try { sessionStorage.setItem('subFinderTab', id); } catch (e) { }
            if (id === 'Logs') loadLog(null);
            if (id === 'Successes') loadSuccesses();
            if (id === 'Errors') loadErrors();
            if (id === 'Order' || id === 'Run') refreshStatus();
        }

        // ---------------------------------------------------------------- settings

        function conditionMet(c) {
            if (!c) return true;
            var v = values[c.Field];
            switch (c.Is) {
                case 'IsTrue': return v === 'true';
                case 'IsFalse': return v !== 'true';
                case 'IsNotNullOrEmpty': return !!v;
                case 'IsNull': return !v;
                case 'IsEqual': return v === c.Value;
                case 'IsNotEqual': return v !== c.Value;
                default: return true;
            }
        }

        function applyConditions() {
            Object.keys(rows).forEach(function (name) {
                rows[name].style.display = conditionMet(fields[name].VisibleIf) ? '' : 'none';
            });
        }

        function choicesFor(field) {
            if (field.Options) return field.Options;
            if (field.Source === 'Libraries') return page.Libraries || [];
            if (field.Source === 'Languages') return page.Languages || [];
            return [];
        }

        function description(field) {
            return field.Description ? h('div', { class: 'sr-help', text: field.Description }) : null;
        }

        function boolControl(field) {
            var box = h('input', { type: 'checkbox', checked: values[field.Name] === 'true',
                onchange: function () { setValue(field.Name, box.checked ? 'true' : 'false'); } });
            redraw[field.Name] = function () { box.checked = values[field.Name] === 'true'; };
            return h('label', { class: 'sr-check' }, [box, h('span', {}, [
                h('strong', { text: field.Label }),
                field.Description ? h('br') : null,
                field.Description ? h('span', { class: 'sr-muted', text: field.Description }) : null
            ])]);
        }

        function selectControl(field) {
            var select = h('select', { id: 'sr_' + field.Name, onchange: function () { setValue(field.Name, select.value); } });
            function fill() {
                select.innerHTML = '';
                choicesFor(field).forEach(function (c) { select.appendChild(h('option', { value: c.Value, text: c.Name })); });
                select.value = values[field.Name] || '';
            }
            fill();
            redraw[field.Name] = fill;
            return h('div', { class: 'sr-field' }, [h('label', { for: 'sr_' + field.Name, text: field.Label }), select, description(field)]);
        }

        function multiSelectControl(field) {
            var choices = choicesFor(field);
            var long = choices.length > 20;
            var filter = long ? h('input', { type: 'text', class: 'sr-filter', placeholder: 'Type to find…', oninput: function () { draw(); } }) : null;
            var chips = h('div', { class: 'sr-chips' });
            var picked = h('div', { class: 'sr-picked sr-muted' });
            var names = {};
            choices.forEach(function (c) { names[c.Value] = c.Name; });

            function draw() {
                var selected = splitList(values[field.Name]);
                var q = filter ? filter.value.trim().toLowerCase() : '';
                chips.innerHTML = '';
                // Picked ones first, so they're easy to see in a long list. Libraries keep their order: it's the order they're done in.
                var shown = field.Source === 'Libraries' ? choices : choices.slice().sort(function (a, b) {
                    return (selected.indexOf(b.Value) >= 0) - (selected.indexOf(a.Value) >= 0);
                });
                shown.forEach(function (c) {
                    var on = selected.indexOf(c.Value) >= 0;
                    if (q && !on && c.Name.toLowerCase().indexOf(q) < 0 && c.Value.toLowerCase().indexOf(q) < 0) return;
                    var box = h('input', { type: 'checkbox', checked: on, onchange: function () {
                        var now = splitList(values[field.Name]).filter(function (v) { return v !== c.Value; });
                        if (box.checked) now.push(c.Value);
                        setValue(field.Name, now.join(','));
                        draw();
                    } });
                    chips.appendChild(h('label', { class: 'sr-chip' + (on ? ' on' : '') }, [box, c.Name]));
                });
                picked.textContent = selected.length
                    ? 'Picked: ' + selected.map(function (v) { return names[v] || v; }).join(', ')
                    : 'Nothing picked.';
            }
            draw();
            redraw[field.Name] = draw;
            return h('div', { class: 'sr-field' }, [h('span', { class: 'sr-label', text: field.Label }), filter, chips, picked, description(field)]);
        }

        function textControl(field) {
            var input = h('input', { id: 'sr_' + field.Name, type: field.Kind === 'int' ? 'number' : 'text', min: field.Min, max: field.Max, step: field.Kind === 'int' ? 1 : null });
            input.value = values[field.Name] || '';
            input.addEventListener('input', function () { setValue(field.Name, input.value); });
            redraw[field.Name] = function () { input.value = values[field.Name] || ''; };
            return h('div', { class: 'sr-field' }, [h('label', { for: 'sr_' + field.Name, text: field.Label }), input, description(field)]);
        }

        // A password or API key: the saved one is never sent to the page, so the box is empty and only says whether one is saved.
        function secretControl(field) {
            var input = h('input', { id: 'sr_' + field.Name, type: 'password', autocomplete: 'new-password', spellcheck: 'false' });
            function fill() {
                input.value = values[field.Name] || '';
                input.placeholder = savedSecrets.indexOf(field.Name) >= 0 ? 'Saved — leave empty to keep it' : 'Not set';
            }
            fill();
            input.addEventListener('input', function () { setValue(field.Name, input.value); });
            redraw[field.Name] = fill;
            return h('div', { class: 'sr-field' }, [h('label', { for: 'sr_' + field.Name, text: field.Label }), input, description(field)]);
        }

        function fieldControl(field) {
            fields[field.Name] = field;
            var node = field.Kind === 'bool' ? boolControl(field)
                : field.Kind === 'multiselect' ? multiSelectControl(field)
                : field.Kind === 'select' ? selectControl(field)
                : field.Kind === 'secret' ? secretControl(field)
                : textControl(field);
            // Settings that only show with another one on are set in a little.
            if (field.VisibleIf && (field.VisibleIf.Is === 'IsTrue' || field.VisibleIf.Is === 'IsEqual')) node.classList.add('sr-indent');
            rows[field.Name] = node;
            return node;
        }

        // ---------------------------------------------------------------- the page's own parts

        function runWidget() {
            var box = h('div', { class: 'sr-status', id: 'srRunStatus', role: 'status' });
            var quota = h('div', { class: 'sr-status', id: 'srRunQuota', role: 'status' });
            showStatus(box, page.Status);
            showStatus(quota, page.Quota);
            return h('div', {}, [
                h('div', { class: 'sr-buttons' }, [
                    h('button', { type: 'button', class: 'sr-btn sr-primary', text: '▶ Run now', onclick: runNow }),
                    h('button', { type: 'button', class: 'sr-btn', text: '■ Stop', onclick: stopRun }),
                    h('span', { class: 'sr-muted', text: 'Run now saves your settings, then starts a run within today\'s downloads.' })
                ]),
                box,
                quota
            ]);
        }

        function quotaWidget() {
            var quota = h('div', { class: 'sr-status', id: 'srOrderQuota', role: 'status' });
            showStatus(quota, page.Quota);
            return quota;
        }

        function accountWidget() {
            var box = h('div', { class: 'sr-status', id: 'srAccountStatus', role: 'status' });
            var test = h('button', { type: 'button', class: 'sr-btn', text: '🔑 Test sign-in', onclick: function () {
                save().then(function (ok) {
                    if (!ok) return;
                    test.disabled = true;
                    showStatus(box, { Caption: 'Sign-in', Text: 'Signing in…', State: 'InProgress' });
                    postJson('SubFinder/Account/Test').then(function (s) {
                        test.disabled = false;
                        showStatus(box, s);
                        refreshStatus();
                    }, function (err) {
                        test.disabled = false;
                        errorText(err).then(function (t) { showStatus(box, { Caption: 'Sign-in', Text: 'Couldn\'t test the sign-in: ' + t, State: 'Failed' }); });
                    });
                });
            } });
            var forget = h('button', { type: 'button', class: 'sr-btn sr-danger', text: 'Forget the saved sign-in', onclick: function () {
                if (!window.confirm('Forget the saved API key, username and password?')) return;
                postJson('SubFinder/Account/Forget').then(function (r) {
                    applySaved(r);
                    showStatus(box, { Caption: 'Sign-in', Text: r.Message, State: 'Succeeded' });
                    refreshStatus();
                }, function (err) {
                    errorText(err).then(function (t) { showStatus(box, { Caption: 'Sign-in', Text: 'Couldn\'t forget it: ' + t, State: 'Failed' }); });
                });
            } });
            var node = h('div', {}, [
                h('div', { class: 'sr-buttons' }, [test, forget,
                    h('span', { class: 'sr-muted', text: 'Test sign-in saves the settings, signs in and shows what\'s left today. It uses no download.' })]),
                box
            ]);
            // Shows with the account's own settings.
            fields.__account = { VisibleIf: { Field: 'UseOwnAccount', Is: 'IsTrue' } };
            rows.__account = node;
            node.classList.add('sr-indent');
            return node;
        }

        // ---------------------------------------------------------------- Successes tab

        function successesWidget() {
            return h('div', {}, [
                h('h3', { text: 'Subtitles kept' }),
                h('div', { class: 'sr-buttons' }, [
                    h('button', { type: 'button', class: 'sr-btn', text: '⟳ Refresh', onclick: function () { loadSuccesses(); } }),
                    h('span', { class: 'sr-muted', text: 'Every subtitle SubFinder downloaded and kept, newest first.' })
                ]),
                h('div', { class: 'sr-status', id: 'srSuccessStatus', role: 'status' }),
                h('div', { id: 'srSuccessList' }),
                h('h3', { text: 'What\'s been kept' }),
                h('div', { class: 'sr-help', text: 'One line per subtitle kept or removed, newest first (subfinder-successes.log in Emby\'s log folder).' }),
                h('div', { class: 'sr-buttons' }, [
                    h('a', { class: 'sr-btn', id: 'srSuccessLogOpen', target: '_blank', rel: 'noopener', text: 'Open in a new window ↗' }),
                    h('a', { class: 'sr-btn', id: 'srSuccessLogDownload', text: '⬇ Download' })
                ]),
                h('textarea', { id: 'srSuccessLogText', rows: 12, readonly: true, spellcheck: 'false' })
            ]);
        }

        function loadSuccesses(after) {
            var status = el('srSuccessStatus');
            if (!el('srSuccessList')) return;
            loadList(status, 'Successes', 'SubFinder/Successes', undefined, function (r) {
                el('srSuccessLogText').value = r.LogText || 'Nothing yet.';
                el('srSuccessLogOpen').href = r.LogOpenUrl;
                el('srSuccessLogDownload').href = r.LogDownloadUrl;
                drawSuccesses(r);
                if (after) refreshCounts();
                if (after && after.Text) showStatus(status, after);
            }, 'Couldn\'t list the subtitles: ');
        }

        function drawSuccesses(r) {
            var list = el('srSuccessList');
            var status = el('srSuccessStatus');
            list.innerHTML = '';
            var items = r.Items || [];
            if (!items.length) {
                showStatus(status, { Caption: 'Successes', Text: 'No subtitle kept yet.', State: 'None' });
                return;
            }
            showStatus(status, { Caption: 'Successes', State: 'Succeeded', Text: r.Total + (r.Total === 1 ? ' subtitle' : ' subtitles') + ' kept.' +
                (r.Total > items.length ? ' The newest ' + items.length + ' are listed.' : '') + (r.Note ? ' ' + r.Note : '') });

            var boxes = [];
            var removeBtn = h('button', { type: 'button', class: 'sr-btn sr-danger', text: 'Remove and try another', disabled: true, onclick: remove });
            var all = h('input', { type: 'checkbox', title: 'Select all', onchange: function () {
                boxes.forEach(function (b) { b.checked = all.checked; });
                update();
            } });
            function update() {
                var n = boxes.filter(function (b) { return b.checked; }).length;
                removeBtn.disabled = n === 0;
                removeBtn.textContent = n > 1 ? 'Remove ' + n + ' and try others' : 'Remove and try another';
                all.checked = n > 0 && n === boxes.length;
            }
            function remove() {
                var picked = boxes.filter(function (b) { return b.checked; }).map(function (b) { return b._id; });
                if (!picked.length) return;
                var what = picked.length === 1 ? 'this subtitle file' : 'these ' + picked.length + ' subtitle files';
                if (!window.confirm('Delete ' + what + '? Each one is marked as bad, so it is never downloaded for its video again and the next run tries another.')) return;
                removeBtn.disabled = true;
                postJson('SubFinder/Successes/Remove', { Ids: picked.join('\n') }).then(function (s) {
                    loadSuccesses(s);
                }, function (err) {
                    errorText(err).then(function (t) { showStatus(status, { Caption: 'Successes', Text: 'Couldn\'t remove: ' + t, State: 'Failed' }); });
                    update();
                });
            }

            var table = h('table', { class: 'sr-table' }, [h('tr', {}, [h('th', {}, [all]), h('th', { text: 'Subtitle' }), h('th', { text: 'Match' }), h('th', { text: 'Kept' })])]);
            items.forEach(function (item) {
                var box = h('input', { type: 'checkbox', onchange: update });
                box._id = item.Id;
                boxes.push(box);
                table.appendChild(h('tr', {}, [
                    h('td', {}, [box]),
                    h('td', {}, [
                        h('div', { class: 'sr-file', text: item.File || item.Video }),
                        h('div', { class: 'sr-folder', text: item.Folder }),
                        item.Missing ? h('div', { class: 'sr-folder', text: 'The file is no longer there.' }) : null,
                        h('div', { class: 'sr-change', text: item.Release }),
                        h('div', { class: 'sr-change', text: (item.Shifted ? 'Moved to fit: ' : 'Timing: ') + (item.Timing || 'not recorded') }),
                        item.LogUrl ? h('div', { class: 'sr-change' }, [h('a', { href: item.LogUrl, target: '_blank', rel: 'noopener', text: item.LogName + ' ↗' })])
                            : (item.LogName ? h('div', { class: 'sr-folder', text: 'Run log deleted (older than the days run logs are kept)' }) : null)
                    ]),
                    h('td', {}, [
                        h('div', { text: (item.Language || '') + (item.Match ? ', ' + item.Match + ' match' : '') }),
                        h('div', { class: 'sr-folder', text: item.Account })
                    ]),
                    h('td', { text: item.When })
                ]));
            });
            var scroller = h('div', { class: 'sr-scroll' }, [table]);
            list.appendChild(h('div', { class: 'sr-card' }, [scroller, h('div', { class: 'sr-buttons' }, [removeBtn,
                h('span', { class: 'sr-muted', text: 'Deletes the ticked subtitle files and blocks them, so the next run downloads a different one.' })])]));
            if (items.length > 10) {
                scroller.style.maxHeight = '40em';
                scroller.style.overflowY = 'auto';
            }
        }

        // ---------------------------------------------------------------- Errors tab

        function errorsWidget() {
            var show = h('select', { id: 'srErrorsShow', onchange: function () { loadErrors(); } }, [
                h('option', { value: 'checks', text: 'Downloads failed the checks' }),
                h('option', { value: 'save', text: 'Couldn\'t be saved' }),
                h('option', { value: 'nothing', text: 'Nothing on offer' }),
                h('option', { value: 'all', text: 'All' })
            ]);
            return h('div', {}, [
                h('h3', { text: 'Videos with no usable subtitle' }),
                h('div', { class: 'sr-buttons' }, [
                    h('label', { class: 'sr-muted', text: 'Show' }), show,
                    h('button', { type: 'button', class: 'sr-btn', text: '⟳ Refresh', onclick: function () { loadErrors(); } })
                ]),
                h('div', { class: 'sr-status', id: 'srErrorsStatus', role: 'status' }),
                h('div', { id: 'srErrorsList' }),
                h('h3', { text: 'What\'s been going on' }),
                h('div', { class: 'sr-help', text: 'Every rejected download, failure and retry across runs, newest first (subfinder-failures.log in Emby\'s log folder). Each line names the run log with the details.' }),
                h('div', { class: 'sr-buttons' }, [
                    h('a', { class: 'sr-btn', id: 'srFailLogOpen', target: '_blank', rel: 'noopener', text: 'Open in a new window ↗' }),
                    h('a', { class: 'sr-btn', id: 'srFailLogDownload', text: '⬇ Download' })
                ]),
                h('textarea', { id: 'srFailLogText', rows: 16, readonly: true, spellcheck: 'false' })
            ]);
        }

        // after: a status to show once the list is drawn again (what Retry said), instead of the list's own summary.
        function loadErrors(after) {
            var status = el('srErrorsStatus');
            if (!el('srErrorsList')) return;
            loadList(status, 'Errors', 'SubFinder/Failures', { Show: el('srErrorsShow').value }, function (r) {
                el('srFailLogText').value = r.LogText || 'Nothing yet.';
                el('srFailLogOpen').href = r.LogOpenUrl;
                el('srFailLogDownload').href = r.LogDownloadUrl;
                var show = el('srErrorsShow');
                var notSaved = r.NotSaved || 0;
                show.options[0].textContent = 'Downloads failed the checks (' + r.Checks + ')';
                show.options[1].textContent = 'Couldn\'t be saved (' + notSaved + ')';
                show.options[2].textContent = 'Nothing on offer (' + r.Nothing + ')';
                show.options[3].textContent = 'All (' + (r.Checks + notSaved + r.Nothing) + ')';
                drawErrors(r);
                if (after) refreshCounts();
                if (after && after.Text) showStatus(status, after);
            }, 'Couldn\'t list the videos: ');
        }

        function drawErrors(r) {
            var list = el('srErrorsList');
            var status = el('srErrorsStatus');
            list.innerHTML = '';
            var items = r.Items || [];
            if (!items.length) {
                showStatus(status, { Caption: 'Errors', Text: 'Nothing on this list.', State: 'Succeeded' });
                return;
            }
            var skipped = items.filter(function (x) { return x.Skipped; }).length;
            showStatus(status, { Caption: 'Errors', State: skipped ? 'Warning' : 'None', Text:
                r.Total + (r.Total === 1 ? ' video' : ' videos') + ' on this list' +
                (r.Total > items.length ? ' (the newest ' + items.length + ' shown)' : '') +
                (skipped ? '; ' + skipped + (skipped === 1 ? ' is' : ' are') + ' skipped by runs now (failed ' + r.MaxRuns + ' runs in a row).' : '.') });

            var boxes = [];
            var retryBtn = h('button', { type: 'button', class: 'sr-btn sr-primary', text: '↻ Retry now', disabled: true, onclick: function () { retry(true); } });
            var laterBtn = h('button', { type: 'button', class: 'sr-btn', text: 'Retry on next run', disabled: true, onclick: function () { retry(false); } });
            var all = h('input', { type: 'checkbox', title: 'Select all', onchange: function () {
                boxes.forEach(function (b) { b.checked = all.checked; });
                update();
            } });
            function update() {
                var n = boxes.filter(function (b) { return b.checked; }).length;
                retryBtn.disabled = laterBtn.disabled = n === 0;
                retryBtn.textContent = n > 1 ? '↻ Retry ' + n + ' now' : '↻ Retry now';
                all.checked = n > 0 && n === boxes.length;
            }
            function retry(now) {
                var picked = boxes.filter(function (b) { return b.checked; }).map(function (b) { return b._path; });
                if (!picked.length) return;
                retryBtn.disabled = laterBtn.disabled = true;
                postJson('SubFinder/Failures/Retry', { Paths: picked.join('\n'), Now: now }).then(function (s) {
                    loadErrors(s);
                    if (now) pollIfRunning({ State: 'InProgress' });
                }, function (err) {
                    errorText(err).then(function (t) { showStatus(status, { Caption: 'Errors', Text: 'Retry failed: ' + t, State: 'Failed' }); });
                    update();
                });
            }

            var table = h('table', { class: 'sr-table' }, [h('tr', {}, [h('th', {}, [all]), h('th', { text: 'Video' }), h('th', { text: 'Tried' }), h('th', { text: 'Last tried' })])]);
            items.forEach(function (item) {
                var box = h('input', { type: 'checkbox', onchange: update });
                box._path = item.Path;
                boxes.push(box);
                var attempts = h('details', {}, [h('summary', { class: 'sr-folder', text: 'Every attempt (' + item.Attempts.length + ')' })]
                    .concat(item.Attempts.map(function (a) {
                        return h('div', { class: 'sr-change' }, [
                            h('b', { text: a.When + ': ' }), a.Reason || '',
                            a.LogUrl ? ' ' : null,
                            a.LogUrl ? h('a', { href: a.LogUrl, target: '_blank', rel: 'noopener', text: a.LogName + ' ↗' }) : (a.LogName ? ' (run log deleted)' : null)
                        ]);
                    })));
                table.appendChild(h('tr', {}, [
                    h('td', {}, [box]),
                    h('td', {}, [
                        h('div', { class: 'sr-file', text: item.File }),
                        h('div', { class: 'sr-folder', text: item.Folder }),
                        h('div', { class: 'sr-change', text: item.LastReason || '' }),
                        attempts
                    ]),
                    h('td', {}, [
                        // A subtitle that couldn't have been saved was never downloaded: that isn't a failed run.
                        item.Kind === 'save' && item.Count === 0 ? null
                            : h('div', { text: item.Count + (item.Count === 1 ? ' run' : ' runs') + (item.Kind !== 'nothing' && r.MaxRuns > 0 ? ' of ' + r.MaxRuns : '') }),
                        item.Skipped ? h('div', { class: 'sr-folder', text: 'Skipped by runs now' }) : null,
                        item.TriedAgain ? h('div', { class: 'sr-folder', text: item.TriedAgain }) : null
                    ]),
                    h('td', { text: item.LastFailed })
                ]));
            });
            var scroller = h('div', { class: 'sr-scroll' }, [table]);
            list.appendChild(h('div', { class: 'sr-card' }, [scroller, h('div', { class: 'sr-buttons' }, [retryBtn, laterBtn,
                h('span', { class: 'sr-muted', text: 'Retry now runs just these, within today\'s downloads. Retry on next run only forgets their failures.' })])]));
            if (items.length > 10) {
                scroller.style.maxHeight = '40em';
                scroller.style.overflowY = 'auto';
            }
        }

        // ---------------------------------------------------------------- Logs tab

        function logsWidget() {
            var select = h('select', { id: 'srLogPick', onchange: function () { loadLog(select.value); } });
            (page.Logs || []).forEach(function (n) { select.appendChild(h('option', { value: n, text: n })); });
            if (!(page.Logs || []).length) select.appendChild(h('option', { value: '', text: 'No runs yet' }));
            var show = h('select', { id: 'srLogShow', onchange: function () { loadLog(select.value); } }, [
                h('option', { value: 'all', text: 'Everything' }),
                h('option', { value: 'problems', text: 'Problems (warnings and errors)' })
            ]);
            var details = h('input', { type: 'checkbox', id: 'srLogHideDetails', checked: true, onchange: function () { loadLog(select.value); } });
            return h('div', {}, [
                h('div', { class: 'sr-field' }, [
                    h('label', { for: 'srLogPick', text: 'Logs' }),
                    select,
                    h('div', { class: 'sr-help', text: 'Pick an older run to see its log.' })
                ]),
                h('div', { class: 'sr-field' }, [h('label', { for: 'srLogShow', text: 'Show' }), show]),
                h('label', { class: 'sr-check' }, [details, h('span', { text: 'Hide details (Debug lines: every subtitle that was left out and why, every video with nothing on offer)' })]),
                h('div', { class: 'sr-buttons' }, [
                    h('a', { class: 'sr-btn', id: 'srLogOpen', target: '_blank', rel: 'noopener', text: 'Open in a new window ↗' }),
                    h('a', { class: 'sr-btn', id: 'srLogDownload', text: '⬇ Download' }),
                    h('button', { type: 'button', class: 'sr-btn', text: '⟳ Refresh', onclick: function () { loadLog(select.value); } })
                ]),
                h('textarea', { id: 'srLogText', rows: 24, readonly: true, spellcheck: 'false' })
            ]);
        }

        function loadLog(name) {
            var select = el('srLogPick');
            if (!select) return;
            // No name (opening the tab): the server sends the newest log, including runs since this page was opened.
            var show = el('srLogShow');
            var hide = el('srLogHideDetails');
            getJson('SubFinder/LogView', { Name: name || '', Show: show ? show.value : 'all', HideDetails: !!(hide && hide.checked) }).then(function (r) {
                el('srLogText').value = r.Text || '';
                var has = !!r.Name;
                [['srLogOpen', r.OpenUrl], ['srLogDownload', r.DownloadUrl]].forEach(function (x) {
                    var a = el(x[0]);
                    a.style.display = has ? '' : 'none';
                    if (has) a.href = x[1];
                });
                if (has) {
                    if (![].some.call(select.options, function (o) { return o.value === r.Name; })) {
                        select.insertBefore(h('option', { value: r.Name, text: r.Name }), select.firstChild);
                    }
                    select.value = r.Name;
                }
            }, function (err) {
                errorText(err).then(function (t) { el('srLogText').value = 'Couldn\'t read the log: ' + t; });
            });
        }

        // ---------------------------------------------------------------- updates: status, Check now, Install now

        function showUpdate(u) {
            var box = el('srUpdateStatus');
            if (!box || !u) return;
            showStatus(box, u.Status);
            var install = el('srUpdateInstall');
            install.style.display = u.Available ? '' : 'none';
            install.textContent = '⬇ Install v' + (u.Available || '') + ' now';
            var notes = el('srUpdateNotes');
            notes.style.display = u.ReleaseUrl ? '' : 'none';
            if (u.ReleaseUrl) notes.href = u.ReleaseUrl;
        }

        function startUpdate(install) {
            // Saved first, so the check goes by "Install updates automatically" as the page shows it.
            save().then(function (ok) {
                if (!ok) return;
                postJson('SubFinder/Update', { Install: install }).then(function (u) {
                    showUpdate(u);
                    pollUpdate(u.Status);
                }, function (err) {
                    errorText(err).then(function (t) { showStatus(el('srUpdateStatus'), { Caption: 'Updates', Text: 'Couldn\'t start: ' + t, State: 'Failed' }); });
                });
            });
        }

        var updateTimer;
        function pollUpdate(status) {
            clearTimeout(updateTimer);
            if (hidden || !status || status.State !== 'InProgress') return;
            updateTimer = setTimeout(function () {
                getJson('SubFinder/Update/Status').then(function (u) {
                    showUpdate(u);
                    pollUpdate(u.Status);
                }, function () { pollUpdate(status); });
            }, 3000);
        }

        function updateWidget() {
            var node = h('div', {}, [
                h('div', { class: 'sr-buttons' }, [
                    h('button', { type: 'button', class: 'sr-btn', text: '🔄 Check for updates now', onclick: function () { startUpdate(false); } }),
                    h('button', { type: 'button', class: 'sr-btn sr-primary', id: 'srUpdateInstall', style: 'display:none', onclick: function () { startUpdate(true); } }),
                    h('a', { class: 'sr-btn', id: 'srUpdateNotes', target: '_blank', rel: 'noopener', style: 'display:none', text: 'Release notes ↗' })
                ]),
                h('div', { class: 'sr-status', id: 'srUpdateStatus', role: 'status' })
            ]);
            // Drawn once it's on the page, since showUpdate finds its parts by id.
            setTimeout(function () { showUpdate(page && page.UpdateStatus); }, 0);
            return node;
        }

        var WIDGETS = { run: runWidget, account: accountWidget, quota: quotaWidget, successes: successesWidget, errors: errorsWidget, logs: logsWidget, update: updateWidget };

        // ---------------------------------------------------------------- draw

        function draw() {
            el('srTitle').textContent = page.Title;
            el('srLead').textContent = page.Description;
            var tabs = el('srTabs');
            var panels = el('srPanels');
            tabs.innerHTML = '';
            panels.innerHTML = '';
            fields = {}; rows = {}; redraw = {};

            page.Tabs.forEach(function (tab) {
                tabs.appendChild(h('button', { type: 'button', class: 'sr-tab', role: 'tab', 'data-tab': tab.Id, text: tab.Name,
                    onclick: function () { showTab(tab.Id); } }));
                var panel = h('section', { class: 'sr-panel', 'data-panel': tab.Id });
                tab.Entries.forEach(function (e) {
                    if (e.Kind === 'heading') panel.appendChild(h('h3', { text: e.Text }));
                    else if (e.Kind === 'field') panel.appendChild(fieldControl(e.Field));
                    else if (WIDGETS[e.Text]) panel.appendChild(WIDGETS[e.Text]());
                });
                if (tab.Help && tab.Help.length) {
                    var dl = h('dl');
                    tab.Help.forEach(function (x) { dl.appendChild(h('dt', { text: x.Setting })); dl.appendChild(h('dd', { text: x.Text })); });
                    panel.appendChild(h('div', { class: 'sr-helpbox' }, [h('h3', { text: 'Help' }), dl]));
                }
                panels.appendChild(panel);
            });
            applyConditions();

            var start = 'Run';
            try { start = sessionStorage.getItem('subFinderTab') || 'Run'; } catch (e) { }
            if (!page.Tabs.some(function (t) { return t.Id === start; })) start = 'Run';
            showTab(start);
        }

        // ---------------------------------------------------------------- load / save / run

        function load() {
            el('srLoadError').textContent = '';
            getJson('SubFinder/Page').then(function (p) {
                page = p;
                values = Object.assign({}, p.Values);
                savedSecrets = p.SavedSecrets || [];
                loaded = true;
                draw();
                refreshCounts();
                setSaveStatus('');
                pollIfRunning(p.Status);
                pollUpdate(p.UpdateStatus && p.UpdateStatus.Status);
            }, function (err) {
                errorText(err).then(function (t) { el('srLoadError').textContent = 'Couldn\'t load the settings: ' + t; });
            });
        }

        // What a save sent back: the values as saved, with the secret boxes emptied again.
        function applySaved(r) {
            values = Object.assign({}, r.Values);
            savedSecrets = r.SavedSecrets || [];
            Object.keys(redraw).forEach(function (k) { redraw[k](); });
            applyConditions();
        }

        function save() {
            if (!loaded) return Promise.resolve(false);
            setSaveStatus('Saving…');
            return postJson('SubFinder/Settings', { Json: JSON.stringify(values) }).then(function (r) {
                if (!r.Ok) {
                    setSaveStatus(r.Message);
                    return false;
                }
                applySaved(r);
                setSaveStatus('Saved.');
                refreshStatus();
                refreshCounts();
                return true;
            }, function (err) {
                return errorText(err).then(function (t) { setSaveStatus('Not saved: ' + t); return false; });
            });
        }

        function showRun(r) {
            if (!r) return;
            showStatus(el('srRunStatus'), r.Status);
            showStatus(el('srRunQuota'), r.Quota);
            showStatus(el('srOrderQuota'), r.Quota);
        }

        function refreshStatus() {
            if (!loaded) return;
            getJson('SubFinder/Status').then(showRun, function () { });
        }

        function runNow() {
            save().then(function (ok) {
                if (!ok) return;
                postJson('SubFinder/Run').then(function (r) {
                    showRun(r);
                    pollIfRunning({ State: 'InProgress' });
                }, function (err) {
                    errorText(err).then(function (t) { showStatus(el('srRunStatus'), { Caption: 'Status', Text: 'Couldn\'t start: ' + t, State: 'Failed' }); });
                });
            });
        }

        function stopRun() {
            postJson('SubFinder/Stop').then(function (r) {
                showRun(r);
                pollIfRunning({ State: 'InProgress' });
            }, function (err) {
                errorText(err).then(function (t) { showStatus(el('srRunStatus'), { Caption: 'Status', Text: 'Couldn\'t stop: ' + t, State: 'Failed' }); });
            });
        }

        // While a run is going, the status line follows it.
        function pollIfRunning(status) {
            clearTimeout(pollTimer);
            if (hidden || !status || (status.State !== 'InProgress' && status.Text !== 'Stopping…')) return;
            pollTimer = setTimeout(function () {
                getJson('SubFinder/Status').then(function (r) {
                    showRun(r);
                    // Found and Errors follow the run as it goes; Still needed is counted again once it has ended.
                    refreshCounts();
                    pollIfRunning(r.Status);
                }, function () { pollIfRunning(status); });
            }, 4000);
        }

        el('srForm').addEventListener('submit', function (e) { e.preventDefault(); save(); return false; });
        el('srSaveTop').addEventListener('click', function () { save(); });
        el('srRunTop').addEventListener('click', function () { showTab('Run'); runNow(); });

        view.addEventListener('viewshow', function () { hidden = false; load(); });
        view.addEventListener('viewhide', function () {
            hidden = true;
            clearTimeout(pollTimer);
            clearTimeout(updateTimer);
            clearTimeout(countsTimer);
        });
    };
});
