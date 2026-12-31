window.addEventListener('mfa:ready', () => {
    const $ = selector => document.querySelector(selector);
    const controls = $('fieldset'), tasks = $('#tasks'), output = $('output');
    const text = (key, fallback) => mfa.i18n.has(key) ? mfa.i18n.t(key) : fallback;
    const actions = {
        async refresh() {
            $('#status').textContent = JSON.stringify(await mfa.status(), null, 2);
            const list = await mfa.task.list();
            tasks.replaceChildren();
            for (const task of list) {
                const option = new Option((task.enabled ? '✓ ' : '') + (task.label || task.name), task.name);
                option.disabled = !task.supported || !task.name || list.filter(t => t.name === task.name).length !== 1;
                tasks.add(option);
            }
            tasks.selectedIndex = [...tasks.options].findIndex(option => !option.disabled);
            $('#run').disabled = tasks.selectedIndex < 0;
        },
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
