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
    window.mfa = {
        i18n,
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
