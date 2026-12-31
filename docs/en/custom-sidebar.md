# Custom sidebar pages (MFA Pages v1)

To add pages to the desktop sidebar, put `mfa.json` next to `interface.json` or `interface.jsonc`. No Project Interface (PI) changes or `__mfa_*` fields are needed. Without a manifest, the sidebar stays unchanged.

## Run the sample

Exit any MFA instance running from the same directory, including tray instances. From the repository root on Windows, run:

```powershell
dotnet build MFAAvalonia.Desktop -c Debug
.\bin\AnyCPU\Debug\MfaPages\RunDemo.cmd
```

Alternatively, set `MFA_PAGES_SAMPLE=1` in the desktop Debug launch configuration. Debug builds copy the [sample project](../../samples/MfaPages) to `MfaPages/` in the output directory. The switch uses that project and `MfaPages/config/` without replacing your existing interface or settings. Published builds exclude the sample.

No device is needed to check the UI. Type in **Overview**, visit **Test guide**, and return. Your input should persist. **Counter** should reset when you leave and return. Switch between English and Chinese and between light and dark themes. **Project** should open inside its tab. To test the confirmation prompts without running tasks or sharing a screenshot, cancel the requests.

## Register pages

```json
{
  "version": 1,
  "home": "Overview",
  "fallback_language": "en-US",
  "pages": [
    {
      "name": "Overview",
      "label": "$demo.overview",
      "description": "$demo.hint",
      "icon": { "source": "./icons/chart.svg", "tint": true },
      "source": "./pages/index.html",
      "permissions": ["task.read", "task.control", "screenshot"],
      "keep_alive": true
    },
    {
      "name": "Guide",
      "label": "$demo.guide",
      "icon": "./icons/book.png",
      "source": "./pages/{locale}.md"
    }
  ]
}
```

- Set `version` to `1`. Restart MFA to reload the manifest. Invalid entries are logged and skipped.
- Optional `home` identifies a page by `name`. MFA moves it to the first position and opens it on startup, keeping the built-in task page. If `home` is absent, unknown, or refers to a `link`, the built-in home remains the default. Other pages follow the built-in pages in array order.
- `name` and `source` are required. Names must be unique, ignoring case. `label` defaults to `name`; the tooltip (`description`) defaults to the label.
- MFA infers `type`: `.html` and `.htm` use `webview`, `.md` and `.markdown` use `markdown`, and HTTP(S) URLs open in a `webview`. Set `"type": "link"` explicitly to open a URL in the system browser.
- Local paths are relative to the manifest directory and can start with `{PROJECT_DIR}/`. Absolute paths, `..`, symlinks and directory junctions are not supported. Relative assets inside a document resolve from its directory.
- MFA loads a page on first selection and normally releases it when you leave. Set `keep_alive` to `true` to preserve state at the cost of extra memory. Changing languages reloads the page if its resolved path changes.

## Icons

Set `icon` to a relative file path. Transparent PNG, ICO and standalone static SVG are recommended. Skia also decodes formats such as JPEG, WebP, BMP and the first frame of a GIF. Files are limited to 4 MiB and bitmaps to 2048 pixels per dimension. Use basic SVG shapes with inline attributes, without DTDs, scripts, external resources, `style` elements or embedded images. Invalid icons fall back to the default.

Other options include `fluent:Calendar`, `fluent:Calendar:Filled`, `emoji:📅`, `path:M0 0 L12 0 L6 12 Z`, or an object:

```json
{
  "source": "./icons/default.svg",
  "light": "./icons/light.svg",
  "dark": "./icons/dark.svg",
  "selected": "./icons/selected.svg",
  "tint": true
}
```

The selected icon takes precedence over `light` or `dark`, with `source` as the fallback. File icons retain their colors by default. `tint: true` uses the alpha channel as a mask for the menu foreground color.

## Localization and themes

Reuse `languages` from `interface.json`. Do not declare language files in `mfa.json`. Add keys such as `"demo.overview": "Overview"` to the existing dictionaries. Use `$demo.overview` in the manifest and `demo.overview` in HTML. Optional `fallback_language` supplies missing translations and localized files when `{locale}` in a page or icon path does not resolve. Missing HTML translations leave the original text intact.

```html
<meta charset="utf-8">
<style>
  body { background:var(--mfa-background); color:var(--mfa-foreground); }
  button { background:var(--mfa-primary); }
</style>
<h1 data-i18n="demo.overview">Overview</h1>
<input data-i18n-placeholder="demo.input" placeholder="Type here">
<script>
  window.addEventListener('mfa:ready', () => {
    const { i18n } = window.mfa;
    console.log(i18n.locale, i18n.t('demo.clicks', { n: 3 }));
    const unsubscribe = i18n.onChange(locale => console.log(locale));
  });
</script>
```

MFA injects `window.mfa` after local HTML navigation completes, then fires `mfa:ready`. Use `data-i18n` on leaf elements because it replaces `textContent`. Attribute translation supports `data-i18n-title`, `data-i18n-placeholder`, `data-i18n-alt` and `data-i18n-aria-label`.

- `mfa.i18n` exposes `locale`, `messages`, `t(key, params)`, `has(key)`, `translate(container)` and `onChange(callback)`. Call `translate` after adding DOM nodes. `onChange` returns an unsubscribe function.
- Use `mfa.theme.mode`, `mfa.theme.colors` and the `mfa:theme` event, or the CSS variables `--mfa-primary`, `--mfa-background`, `--mfa-foreground` and `--mfa-card-background`.

The native WebView requires WebView2 on Windows. Local documents load from `file:` and cannot navigate to another document. Bundle CSS and classic scripts locally; check browser restrictions before using modules or `fetch`. Remote pages allow HTTP(S) navigation and redirects within the tab but receive no SDK, dictionary or theme variables. Both modes block new windows.

## Current instance API

Only the selected, visible local HTML page can call these methods. Declare `permissions` per page; none are granted by default. The example grants all three permissions for testing. Request only what your page needs. Remote URLs and Markdown cannot use the API.

| Permission | Method (returns a Promise) | Result |
| --- | --- | --- |
| `task.read` | `mfa.status()` | `{ instance, resource, controller, connected, running }` |
| `task.read` | `mfa.task.list()` | Queue entries `{ name, label, enabled, supported }`. `enabled` means checked. |
| `task.control` | `mfa.task.start()` | Start checked tasks using the built-in queue behavior. |
| `task.control` | `mfa.task.run(name)` | Run one supported task by exact, unique name, even if unchecked. Arbitrary Pipeline entries are not accepted. |
| `task.control` | `mfa.task.stop()` | Request a stop for the current instance. |
| `screenshot` | `mfa.screenshot()` | A PNG data URL for `img.src`, or `false` if cancelled or unavailable. Requires a connected controller. |

```js
window.addEventListener('mfa:ready', () => {
  document.querySelector('#refresh').onclick = async () => {
    try {
      const status = await mfa.status();
      const tasks = await mfa.task.list();
      console.log(status, tasks);
    } catch (error) { console.warn(error.message); }
  };
});
```

MFA asks for confirmation before every task control action or screenshot. Switching instances during confirmation does not redirect an action to the new instance. Task controls return `true` when submitted, not when completed, and `false` on cancellation or failed startup checks. Await calls sequentially and handle errors such as `permission_denied`, `inactive_page`, `busy` and `operation_failed`. A timeout does not stop a task. See [demo.js](../../samples/MfaPages/pages/demo.js) for working button handlers.

**Use trusted resource packages only.** Local scripts can read project translations and may access the network. Navigation restrictions are not a network sandbox. Do not load untrusted scripts in a privileged page.
