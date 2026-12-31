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
    let sequence = 0;
    const pending = new Map();
    function call(permission, method, name) {
        return new Promise((resolve, reject) => {
            if (!state.permissions.includes(permission)) throw new Error('permission_denied');
            if (typeof window.invokeCSharpAction !== 'function') throw new Error('bridge_unavailable');
            if (pending.size >= 16) throw new Error('busy');
            if (name !== undefined && (typeof name !== 'string' || JSON.stringify(name).length > 7900))
                throw new Error('invalid_name');
            const id = ++sequence;
            const timer = setTimeout(() => {
                pending.delete(id);
                reject(new Error('timeout'));
            }, 120000);
            pending.set(id, {resolve, reject, timer});
            try { window.invokeCSharpAction(JSON.stringify({id, token:state.token, method, name})); }
            catch (error) { clearTimeout(timer); pending.delete(id); reject(error); }
        });
    }
    window.mfa = {
        i18n,
        status: () => call('task.read', 'status'),
        task: {
            list: () => call('task.read', 'task.list'),
            start: () => call('task.control', 'task.start'),
            run: name => call('task.control', 'task.run', name),
            stop: () => call('task.control', 'task.stop')
        },
        screenshot: () => call('screenshot', 'screenshot'),
        receive({id, result, error, document}) {
            const request = pending.get(id);
            if (!request || document !== state.token.slice(0, 12)) return;
            pending.delete(id);
            clearTimeout(request.timer);
            if (error) request.reject(new Error(error));
            else request.resolve(result);
        },
        get theme() { return state.theme; },
        update(next) {
            const changed = next.locale !== state.locale;
            const themeChanged = JSON.stringify(state.theme) !== JSON.stringify(next.theme);
            state = next;
            if (changed) {
                i18n.translate();
                window.dispatchEvent(new Event('mfa:language'));
            }
            if (themeChanged) window.dispatchEvent(new Event('mfa:theme'));
        }
    };
    i18n.translate();
    window.dispatchEvent(new Event('mfa:ready'));
})
