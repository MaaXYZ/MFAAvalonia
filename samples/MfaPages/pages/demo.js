window.addEventListener('mfa:ready', () => {
    const $ = selector => document.querySelector(selector);
    const controls = $('fieldset'), tasks = $('#tasks'), output = $('output');
    const text = (key, fallback) => mfa.i18n.has(key) ? mfa.i18n.t(key) : fallback;
    async function loadTabs() {
        try {
            const tabs = await mfa.tabs.list();
            $('#tabs').replaceChildren(...tabs.filter(tab => !tab.selected)
                .map(tab => new Option(tab.label || tab.id, tab.id)));
            $('#openTab').disabled = !$('#tabs').value;
        } catch (error) { output.textContent = error.message; }
    }
    mfa.i18n.onChange(loadTabs);
    loadTabs();
    $('#version').textContent = `MFA SDK ${mfa.sdk.version}`;
    const logEvent = (event, value) => {
        $('#events').textContent = event + ' ' + JSON.stringify(value);
    };
    for (const event of ['page.show', 'task.progress', 'queue.completed', 'controller.connected',
                         'controller.disconnected', 'resource.changed', 'option.changed']) {
        mfa.on(event, data => logEvent(event, data));
    }
    function fill(selector, items) {
        const select = $(selector);
        select.replaceChildren(...items.map(item => new Option(item.label || item.name, item.id || item.name, false, item.selected)));
        select.disabled = !items.length;
    }
    async function loadInstances() {
        const items = await mfa.instance.list();
        fill('#instances', items.map(i => ({...i, selected:i.active})));
    }
    mfa.on('instance.changed', () => refresh().catch(err => output.textContent = err.message));
    mfa.on('log.appended', log => {
        const events = $('#events');
        events.textContent = (events.textContent + '\n' + log.time + ' ' + log.message).slice(-6000);
        events.scrollTop = events.scrollHeight;
    });
    mfa.on('preview.frame', frame => { $('#preview').src = frame; $('#preview').hidden = false; });
    function clearPreview() { $('#preview').hidden = true; $('#preview').removeAttribute('src'); }
    mfa.on('preview.stopped', clearPreview);
    mfa.on('page.hide', clearPreview);
    loadInstances().catch(err => output.textContent = err.message);
    const readValues = new Map();
    function resetFields() {
        readValues.clear();
        $('#fields').replaceChildren();
        $('#apply').hidden = true;
    }
    tasks.onchange = resetFields;
    async function refresh() {
        resetFields();
        await loadInstances();
        const [status, list, controllers, resources, devices] = await Promise.all([
            mfa.status(), mfa.task.list(), mfa.controller.list(), mfa.resource.list(), mfa.controller.devices()
        ]);
        $('#status').textContent = JSON.stringify(status, null, 2);
        fill('#controllers', controllers);
        fill('#resources', resources);
        fill('#devices', devices);
        const last = tasks.value;
        tasks.replaceChildren();
        for (const task of list) {
            const option = new Option((task.enabled ? '✓ ' : '') + (task.label || task.name), task.id);
            option.disabled = !task.supported;
            tasks.add(option);
        }
        const valid = [...tasks.options].filter(o => !o.disabled);
        tasks.selectedIndex = (valid.find(o => o.value === last) || valid[0])?.index ?? -1;
        $('#run').disabled = $('#check').disabled = $('#options').disabled = !valid.length;
        $('#controller').disabled = !controllers.length;
        $('#resource').disabled = !resources.length;
        $('#device').disabled = !devices.length;
    }
    async function change(action) {
        const result = await action;
        await refresh();
        return result;
    }
    for (const event of ['node.started', 'node.completed', 'node.failed', 'node.focus'])
        mfa.on(event, data => logEvent(event, data));
    const actions = {
        async presets() {
            const presets = await mfa.preset.list();
            logEvent('preset', presets.length ? await mfa.preset.get(presets[0].name) : []);
        },
        usePreset: () => change(mfa.preset.apply('QuickDemo')),
        nativeTask: () => mfa.tabs.openTask(tasks.value, 'Mode'),
        async readData() {
            logEvent('reports', [await mfa.data.list('reports', '', {page:1, pageSize:2}), await mfa.data.readJson('reports', 'results.json')]);
        },
        replay: () => mfa.data.openReport('reports', 'replay.html'),
        report: () => mfa.data.openReport('reports', 'summary.txt'),
        watch: () => mfa.node.subscribe(['Demo']),
        async openTab() {
            if (!await mfa.tabs.open($('#tabs').value)) return false;
        },
        refresh,
        switchInstance: () => change(mfa.instance.switch($('#instances').value)),
        newInstance: () => change(mfa.instance.create()),
        closeInstance: () => change(mfa.instance.close($('#instances').value)),
        async runtime() {
            const [instance, tasker, controller, connected] = await Promise.all([
                mfa.instance.current(), mfa.tasker.current(), mfa.controller.current(), mfa.controller.isConnected()
            ]);
            $('#status').textContent = JSON.stringify({instance, tasker, controller, connected}, null, 2);
        },
        live: () => mfa.preview.start(500),
        async endLive() { await mfa.preview.stop(); clearPreview(); },
        async recognize() { logEvent('recognition', await mfa.recognition.run('Demo')); },
        pipeline: () => mfa.pipeline.run('Demo'),
        async history() { logEvent('history', await mfa.history.stats()); },
        async message() {
            if (!await mfa.tabs.send('page:Counter', {increment:1})) return false;
            return mfa.tabs.open('page:Counter');
        },
        controller: () => change(mfa.controller.select($('#controllers').value)),
        resource: () => change(mfa.resource.select($('#resources').value)),
        device: () => change(mfa.controller.selectDevice($('#devices').value)),
        scan: () => change(mfa.controller.refresh()),
        connect: () => change(mfa.controller.connect()),
        disconnect: () => change(mfa.controller.disconnect()),
        async check() {
            const task = await mfa.task.get(tasks.value);
            return change(mfa.task.check(task.id, !task.enabled));
        },
        async options() {
            resetFields();
            const schema = await mfa.option.schema(tasks.value);
            function render(field, parent) {
                const key = field.path ?? field.name;
                const group = document.createElement('div');
                group.textContent = field.label || field.name;
                if (field.type === 'input') {
                    const inputs = field.fields.map(f => {
                        const input = document.createElement('input');
                        input.name = f.name;
                        input.placeholder = f.label || f.name;
                        input.value = field.value[f.name] ?? '';
                        group.append(input);
                        return input;
                    });
                    readValues.set(key, () => Object.fromEntries(inputs.map(input => [input.name, input.value])));
                } else {
                    const select = document.createElement('select');
                    select.multiple = field.type === 'checkbox';
                    const selected = select.multiple ? field.value : [field.value];
                    for (const choice of field.choices ?? [])
                        select.add(new Option(choice.label || choice.name, choice.name, false, selected.includes(choice.name)));
                    group.append(select);
                    readValues.set(key, () => select.multiple ? [...select.selectedOptions].map(o => o.value) : select.value);
                }
                parent.append(group);
                if (field.children?.length) {
                    const children = document.createElement('div');
                    group.append(children);
                    const update = () => {
                        const value = readValues.get(key)();
                        const selected = Array.isArray(value) ? value : [value];
                        const paths = field.choices.filter(c => selected.includes(c.name)).flatMap(c => c.options);
                        for (const child of children.children) child.hidden = !paths.includes(child.dataset.path);
                    };
                    for (const child of field.children) render(child, children);
                    group.querySelector('select').onchange = update;
                    update();
                }
                group.dataset.path = key;
                const read = readValues.get(key);
                readValues.set(key, () => group.closest('[hidden]') ? undefined : read());
            }
            for (const field of schema) render(field, $('#fields'));
            $('#apply').hidden = !schema.length;
            logEvent('schema', schema.map(f => f.name));
        },
        async apply() {
            const values = Object.fromEntries([...readValues].map(([key, read]) => [key, read()]));
            const saved = await mfa.option.setMany(tasks.value, values);
            if (saved) await refresh();
            return saved;
        },
        async save() {
            await mfa.storage.set('note', $('main > input').value);
            await mfa.ui.toast({message:text('demo.saved', '已保存'), type:'success'});
        },
        async load() { $('main > input').value = await mfa.storage.get('note') ?? ''; },
        async logs() { $('#events').textContent = (await mfa.log.list()).map(l => `${l.time} ${l.message}`).join('\n'); },
        run: () => mfa.task.run(tasks.value),
        start: () => mfa.task.start(),
        stop: () => mfa.task.stop(),
        async shot() {
            const preview = $('#preview');
            preview.hidden = true;
            preview.removeAttribute('src');
            const png = await mfa.screenshot();
            if (!png) return false;
            preview.src = png;
            preview.hidden = false;
        }
    };
    for (const id of ['device', 'controller', 'resource']) $('#' + id).disabled = true;
    controls.disabled = false;
    for (const [id, action] of Object.entries(actions)) {
        $('#' + id).onclick = async () => {
            controls.disabled = true;
            output.textContent = '…';
            try {
                const result = await action();
                output.textContent = result === false ? text('demo.cancel', '已取消或当前无法执行') :
                    result === true ? text('demo.accepted', '请求已提交，请刷新状态') : '';
            } catch (error) { output.textContent = error.message; }
            finally { controls.disabled = false; }
        };
    }
});
