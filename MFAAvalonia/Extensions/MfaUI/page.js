// Called after local navigation and again when the host language or theme changes.
(state => {
    if (location.protocol !== 'file:' || window !== top) return;
    const root = document.documentElement;
    root.lang = state.locale;
    root.style.colorScheme = state.theme.mode;
    for (const [key, value] of Object.entries(state.theme.colors))
        root.style.setProperty('--mfa-' + key, value);
    if (typeof window.mfa?.update === 'function') {
        window.mfa.update(state);
        return;
    }
    const originals = new WeakMap();
    const lookup = key => Object.hasOwn(state.messages, key) ? state.messages[key] : state.messages['$' + key];
    const i18n = {
        get locale() { return state.locale; },
        get messages() { return state.messages; },
        has: key => lookup(key) != null,
        t(key, args = {}) {
            return (lookup(key) ?? key).replace(/\{(\w+)\}/g, (match, name) => args[name] ?? match);
        },
        translate(container = document) {
            for (const attr of ['', 'title', 'placeholder', 'alt', 'aria-label']) {
                const name = attr ? 'data-i18n-' + attr : 'data-i18n';
                const selector = '[' + name + ']';
                const nodes = [...container.querySelectorAll(selector)];
                if (container.matches?.(selector)) nodes.push(container);
                for (const node of nodes) {
                    if (!originals.has(node)) originals.set(node, {});
                    const original = originals.get(node);
                    if (!(attr in original)) original[attr] = attr ? node.getAttribute(attr) : node.textContent;
                    const text = lookup(node.getAttribute(name)) ?? original[attr];
                    if (!attr) node.textContent = text;
                    else if (text == null) node.removeAttribute(attr);
                    else node.setAttribute(attr, text);
                }
            }
        },
        onChange(callback) {
            const handler = () => callback(state.locale);
            window.addEventListener('mfa:language', handler);
            return () => window.removeEventListener('mfa:language', handler);
        }
    };
    const listeners = new Map();
    const methods = new Map();
    for (const [permission, names] of Object.entries(state.capabilities))
        for (const name of names) methods.set(name, permission);
    function emit(type, data) {
        for (const fn of [...(listeners.get(type) || [])]) {
            try { fn(data); } catch (err) { console.error(err); }
        }
    }
    function on(type, fn) {
        if (typeof fn !== 'function') throw new TypeError('callback');
        if (!listeners.has(type)) listeners.set(type, new Set());
        listeners.get(type).add(fn);
        return () => listeners.get(type)?.delete(fn);
    }
    const failure = code => Object.assign(new Error(code), {code});
    let sequence = 0;
    let pending;
    let queued = 0;
    let visibility = 0;
    let tail = Promise.resolve();
    function call(method, arg) {
        if (!state.permissions.includes(methods.get(method))) return Promise.reject(failure('permission_denied'));
        if (typeof window.invokeCSharpAction !== 'function') return Promise.reject(failure('bridge_unavailable'));
        if (queued >= 32) return Promise.reject(failure('busy'));
        const id = ++sequence;
        const epoch = visibility;
        let body;
        try {
            const name = typeof arg === 'string' ? arg : JSON.stringify(arg);
            body = JSON.stringify({id, token:state.token, method, name});
            if (body.length > 8192) return Promise.reject(failure('request_too_large'));
        } catch { return Promise.reject(failure('invalid_arguments')); }
        // Serialize calls from independent UI components. Never retry a timed-out action.
        queued++;
        const request = tail.then(() => new Promise((resolve, reject) => {
            if (epoch !== visibility) return reject(failure('inactive_page'));
            const timer = setTimeout(() => reject(failure('timeout')), 120000);
            pending = {id, resolve, reject, timer};
            window.invokeCSharpAction(body);
        })).finally(() => {
            clearTimeout(pending?.timer);
            pending = undefined;
            queued--;
        });
        tail = request.catch(() => {});
        return request;
    }
    const supported = new Set([...methods.keys(), 'option.set', 'option.list', 'task.status',
        'controller.screenshot', 'controller.status', 'app.info', 'app.project',
        'permissions.list', 'permissions.has', 'on', 'off']);
    const api = {
        i18n, on, off: (type, fn) => listeners.get(type)?.delete(fn),
        sdk: {version: '1.0.0', supports: name => supported.has(name)},
        permissions: {list: () => [...state.permissions], has: permission => state.permissions.includes(permission)},
        app: {info: () => ({...state.app, language:state.locale}), project: () => ({...state.project})},
        event(document, type, data) {
            if (document !== state.token.slice(0, 12)) return;
            if (type === 'page.hide') visibility++;
            emit(type, data);
        },
        receive({id, result, error, document}) {
            if (!pending || pending.id !== id || document !== state.token.slice(0, 12)) return;
            if (error) pending.reject(failure(error));
            else pending.resolve(result);
        },
        get theme() { return state.theme; },
        update(next) {
            const changed = next.locale !== state.locale;
            const themeChanged = JSON.stringify(state.theme) !== JSON.stringify(next.theme);
            state = next;
            if (changed) {
                i18n.translate();
                window.dispatchEvent(new Event('mfa:language'));
                emit('app.languageChanged', state.locale);
            }
            if (themeChanged) {
                window.dispatchEvent(new Event('mfa:theme'));
                emit('app.themeChanged', state.theme);
            }
        }
    };
    for (const method of methods.keys()) {
        const [group, key] = method.split('.');
        if (key) (api[group] ??= {})[key] = arg => call(method, arg);
        else api[group] = () => call(method);
    }
    Object.assign(api.task, {
        check: (task, enabled) => call('task.check', {task, enabled}),
        checkAll: enabled => call('task.checkAll', {enabled})
    });
    Object.assign(api.option, {
        schema: task => call('option.schema', {task}),
        validate: task => call('option.validate', {task}),
        get: (task, key) => call('option.get', {task, key}),
        set: (task, key, value) => call('option.setMany', {task, values:{[key]:value}}),
        setMany: (task, values) => call('option.setMany', {task, values}),
        reset: (task, key) => call('option.reset', {task, values:{[key]:null}})
    });
    Object.assign(api.storage, {
        get: (key, options) => call('storage.get', {key, scope:options?.scope}),
        set: (key, value, options) => call('storage.set', {key, value, scope:options?.scope}),
        remove: (key, options) => call('storage.remove', {key, scope:options?.scope})
    });
    api.tabs.openTask = (task, option) => call('tabs.openTask', {task, option});
    api.data.list = (root, path = '', pagination) => call('data.list', {root, path, pagination});
    for (const key of ['readJson', 'image', 'openReport'])
        api.data[key] = (root, path = '') => call('data.' + key, {root, path});
    api.tabs.send = (id, data) => call('tabs.send', {id, data});
    let previewEpoch = 0;
    on('page.hide', () => { previewEpoch++; });
    api.preview.start = async (interval = 500) => {
        const epoch = ++previewEpoch;
        if (!await call('preview.start') || epoch !== previewEpoch) return false;
        const tick = async () => {
            if (epoch !== previewEpoch) return;
            try {
                const frame = await call('preview.frame');
                if (epoch !== previewEpoch) return;
                if (frame) emit('preview.frame', frame);
                setTimeout(tick, Math.max(250, Number(interval) || 500));
            } catch (error) {
                if (epoch === previewEpoch) emit('preview.stopped', error.code);
            }
        };
        tick();
        return true;
    };
    api.preview.stop = () => { previewEpoch++; return call('preview.stop'); };
    api.controller.screenshot = api.screenshot;
    api.controller.status = api.controller.current;
    api.task.status = api.task.progress;
    api.option.list = api.option.schema;
    window.mfa = api;
    i18n.translate();
    window.dispatchEvent(new Event('mfa:ready'));
})
