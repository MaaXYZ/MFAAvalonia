# Custom sidebar pages (MFA Pages SDK 1.0.0)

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
      "permissions": ["task.read", "task.control", "screenshot", "navigation"],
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

Only the selected, visible local HTML page can call these methods. Declare `permissions` per page; none are granted by default. The example grants four permissions for testing. Request only what your page needs. Remote URLs and Markdown cannot use the API.

| Permission | Method (returns a Promise) | Result |
| --- | --- | --- |
| `task.read` | `mfa.status()` | `{ instance, resource, controller, connected, running }` |
| `task.read` | `mfa.task.list()` | Queue entries `{ name, label, enabled, supported }`. `enabled` means checked. |
| `task.control` | `mfa.task.start()` | Start checked tasks using the built-in queue behavior. |
| `task.control` | `mfa.task.run(name)` | Run one supported task by exact, unique name, even if unchecked. Arbitrary Pipeline entries are not accepted. |
| `task.control` | `mfa.task.stop()` | Request a stop for the current instance. |
| `screenshot` | `mfa.screenshot()` | A PNG data URL for `img.src`, or `false` if cancelled or unavailable. Requires a connected controller. |
| `navigation` | `mfa.tabs.list()` | Available sidebar pages as an array of `{ id, label, selected }`. |
| `navigation` | `mfa.tabs.open(id)` | `true` if the request was accepted; `false` if the target is unavailable. |

Use `await mfa.tabs.open('tasks')` to return to the task page or `await mfa.tabs.open('page:Guide')` to open a custom page. Built-in IDs are `tasks`, `monitor`, `screenshot` and `settings`. Custom IDs use `page:` followed by the manifest `name`. Use IDs from `list()`, not translated labels. Hidden, disabled and external `link` entries are excluded. Navigation does not switch instances or grant task or screenshot access. Leaving a page without `keep_alive` releases it.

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

MFA asks for confirmation before every task control action or screenshot. Switching instances during confirmation does not redirect an action to the new instance. Task controls return `true` when submitted, not when completed, and `false` on cancellation or failed startup checks. The SDK queues calls sequentially. Handle errors such as `permission_denied`, `inactive_page`, `busy` and `operation_failed`. A timeout does not stop a task. See [demo.js](../../samples/MfaPages/pages/demo.js) for working button handlers.

**Use trusted resource packages only.** Local scripts can read project translations and may access the network. Navigation restrictions are not a network sandbox. Do not load untrusted scripts in a privileged page.

## Custom dashboards

Include the [TypeScript declarations](../../sdk/mfa.d.ts) in `tsconfig.json` or reference a local copy with `/// <reference path="./mfa.d.ts" />`. No extra script is needed. `mfa.sdk.version` returns `1.0.0`. `mfa.sdk.supports(method)` checks method availability. Use `mfa.permissions.list()` or `.has(permission)` to check the known permissions declared by this page. `mfa.app.info()` and `mfa.app.project()` return host and project metadata synchronously.

| Permission | Methods (omit the `mfa.` prefix here) |
| --- | --- |
| `task.read` | `task.get(id)`, `task.current()`, `task.progress()`, `task.status()` |
| `task.control` | `task.runMany(ids)` runs in the supplied order without changing stored order or checkboxes |
| `task.write` | `task.check(id, enabled)`, `task.checkAll(enabled)`, `task.reorder(ids)` requires a full permutation |
| `option.read` | `option.schema(id)`, `option.list(id)`, `option.get(id, key)`, `option.validate(id)` |
| `option.write` | `option.set(id, key, value)`, `option.setMany(id, values)`, `option.reset(id, key)` |
| `controller.read` | `controller.list()`, `controller.current()`, `controller.status()`, `controller.devices()` |
| `controller.control` | `controller.select(name)`, `controller.selectDevice(id)`, `controller.refresh()`, `controller.connect()`, `controller.reconnect()`, `controller.disconnect()` |
| `resource.read` / `resource.control` | `resource.list()`, `resource.current()` / `resource.select(name)` |
| `instance.read` / `instance.control` | `instance.list()`, `instance.current()` / `instance.switch(id)` for open instances |
| `navigation` | `tabs.current()` returns an ID; `tabs.home()` opens the default home |
| `log.read` | `log.list()` returns up to 100 recent runtime entries, not log files |
| `ui` | `ui.toast({message, title?, type?, duration?})` (milliseconds), `ui.alert({message})`, `ui.confirm({message})` |
| `storage` | `storage.get(key, options?)`, `storage.set(key, value, options?)`, `storage.remove(key, options?)` |

Identify tasks by unique PI name or by row ID from `task.list()`. Refresh IDs after a queue reload, instance switch or device discovery. `controller.screenshot()` aliases `screenshot()` and requires the same separate permission. Device, resource, instance, task and option mutations require native confirmation. `ui.confirm()` does not grant permission. Cancellation returns `false`; rejected calls expose `error.code`. Refresh state when returning to a page or switching instances.

Options support applicable select, switch, checkbox and plain input definitions, including [nested options](#nested-options-and-navigation). Pass a case name, an array of case names or a field/value object. A single input accepts a scalar. Yes/No switches also accept booleans. `null` resets to the project default. Batch updates validate before committing. Password, file, directory and hotkey options are excluded.

`options.scope` can be `page` (default, private), `instance` (shared within an instance) or `project` (shared across the project). Each scope holds up to 256 KiB. Requests including the JSON envelope are limited to 8192 characters. Storage is plaintext; do not save secrets. Logs and device labels may include local system information.

Try this from a button in the standalone sample with `task.read`, `option.write` and `ui`:

```js
window.addEventListener('mfa:ready', () => {
  const unsubscribe = mfa.on('task.progress', ({ completed, total }) => {
    console.log(`${completed}/${total}`);
  });
  document.querySelector('#apply').onclick = async () => {
    try {
      const task = await mfa.task.get('Demo');
      if (await mfa.option.setMany(task.id, { Mode: 'Quick', Count: 3 })) {
        await mfa.ui.toast({ type: 'success', message: 'Saved' });
      }
    } catch (error) { console.warn(error.code); }
  };
});
```

`mfa.on(event, callback)` returns an unsubscribe function. Alternatively use `mfa.off(event, callback)`. Data events require the corresponding read permission and are not replayed after a page was hidden. `option.changed` invalidates cached values; re-read the options. `queue.completed` means the queue became idle, not that every task succeeded.

- `page.show`, `page.hide`, `app.languageChanged`, `app.themeChanged`
- `instance.changed`, `controller.changed`, `controller.connected`, `controller.disconnected`, `resource.changed`
- `queue.started`, `queue.completed`, `task.changed`, `task.progress`, `task.started`, `task.completed`, `task.failed`, `task.stopped`
- `option.changed`, `log.appended`

## Runtime, monitoring and page communication

After `mfa:ready`, query the active instance with the following methods. They require `instance.read`, `tasker.read`, `controller.read` and `controller.read`, respectively. They return snapshots without connecting to a device or exposing native handles. `tasker.current()` returns `null` when there is no main Tasker, even if a controller is selected. `tasker.running` describes native execution; use `task.progress()` for queue state.

```js
const instance = await mfa.instance.current();
const tasker = await mfa.tasker.current();
const controller = await mfa.controller.current();
const connected = await mfa.controller.isConnected();
```

| Permission | Methods and behavior (omit `mfa.`) |
| --- | --- |
| `instance.control` | `instance.create()` copies the last instance configuration like the native UI. `instance.switch(id)` activates a tab. `instance.close(id)` refuses the last or a running instance. All require confirmation. |
| `log.read` | `log.list()` returns the latest 100 entries; subscribe to new entries with `on('log.appended', fn)`. |
| `preview` | `preview.start(500)` requests continuous screen sharing. The interval is in milliseconds, minimum 250. The `preview.frame` event carries a PNG data URL. Call `preview.stop()` to stop. Hiding the page, switching instances or disconnecting revokes sharing. Restarting requires confirmation. `preview.stopped` reports polling errors. |
| `badge` | `tabs.setBadge(3)` updates this page’s badge. Zero clears it; values above 99 display as `99+`. |
| `messaging` | `tabs.send('page:Counter', {increment: 1})` sends JSON to another local HTML page. Both pages need permission. The recipient receives `tabs.message` with `{from, data}` when next shown. Each inbox holds up to 16 messages in memory. Success means queued, not processed. Switching tabs also requires `navigation`. |
| `history.read` | `history.list()` returns the latest 500 task and Pipeline runs, newest first. `history.stats()` returns `total/succeeded/failed/stopped/durationMs` for this window. Recording starts when a local page declares this permission. History is stored by project and instance, excluding inputs, logs and screenshots. |

```js
mfa.on('preview.frame', url => { document.querySelector('img').src = url; });
mfa.on('tabs.message', ({from, data}) => {
  if (from === 'page:Overview' && data?.increment === 1) console.log('Received');
});
```

### Recognition nodes and Pipeline entries

Declare both permissions and exact, case-sensitive names on the local page in `mfa.json`. Do not load untrusted scripts in a privileged page.

```json
{
  "name": "Panel", "source": "./pages/panel.html",
  "permissions": ["recognition", "pipeline"],
  "recognition_nodes": ["ReadScore"], "pipeline_entries": ["Collect"]
}
```

- `await mfa.recognition.run('ReadScore')` uses a fresh device screenshot and the resource node’s recognition settings without executing its action or successors. The result is `{name, algorithm, hit, box, detail}`. `box` is `[x,y,width,height]`; oversized raw details return `null`.
- `await mfa.pipeline.run('Collect')` runs the full flow including successors. Pages cannot supply Pipeline overrides. `true` means submitted, not completed. Use `task.stop()` with `task.control` to stop it.
- Both require a connected, idle instance and confirmation on each call. Cancellation returns `false`; unlisted names fail with `node_not_allowed`. The Debug sample uses `Demo` with `DirectHit` and `DoNothing` and does not click the device.

## Working with the native task page

Add a local page under `pages` in `mfa.json`. Grant only the permissions you need. PI tasks, presets and translations still come from `interface.json`.

```json
{
  "name": "Dashboard",
  "source": "./pages/index.html",
  "permissions": ["task.read", "option.read", "option.write", "navigation",
                  "preset.read", "preset.apply", "node.read", "data.read"],
  "data_roots": {
    "catalog": "{PROJECT_DIR}/resource/catalog",
    "reports": "{PI_USER_DATA_DIR}/reports"
  }
}
```

```js
window.addEventListener('mfa:ready', async () => {
  for (const event of ['node.started', 'node.completed', 'node.failed', 'node.focus'])
    mfa.on(event, ({name, message, text}) => console.log(name, message, text));
  await mfa.node.subscribe(['Demo']);
  const tree = await mfa.option.schema('Demo');
  const presets = await mfa.preset.list();
  console.log(tree, presets);
});
```

### Nested options and navigation

`option.schema(task)` retains the root array and recursively describes applicable, safe options. `children` includes inactive branches. `choices[].options` links each case to child paths. `selected` describes the case; `active` reflects ancestor selections. Reading inactive branches does not change saved values. Cycles are truncated; the limits are 28 levels and 2,048 expanded Option nodes, including inactive branches. Cases do not count. Multiple cases of one parent share a child of the same name; different parent paths count separately.

Use a unique name or the returned JSON Pointer-style `path` with `get/set/setMany/reset`. Use paths for duplicate names. `await mfa.option.setMany('Demo', { '/Mode/Count': 3, '/Mode': 'Quick' })` validates the final branch regardless of key order. Inactive children fail with `inactive_option`. Changes are saved together only after native validation.

`await mfa.tabs.openTask('Demo', '/Mode/Count')` opens the native task page, selects the task and attempts to scroll to the active option. Omit the second argument to select just the task. Requires `navigation` and `task.read`, plus `option.read` for an option. A `true` reply means navigation was accepted; the source page may unload immediately.

### Presets, node events and data

- `preset.read`: `preset.list()` filters presets by controller and resource. `preset.get(name)` returns the name, label and ordered task summaries without raw options. With `preset.apply`, `await mfa.preset.apply('QuickDemo')` replaces the queue through the native preset flow after confirmation. It does not start tasks. Refresh task IDs afterwards.
- `node.read`: register listeners and then call `node.subscribe(names)` to set a document-wide exact name filter. The default and `[]` disable delivery; `null` matches all. Delivery pauses while hidden. Events cover Pipeline node start, success, failure and resolved focus text. `message` is the MaaFW message name; `text` is for focus only. Embedded images, text over 4,096 characters, raw callbacks and screenshots are omitted.
- `data.read`: restrict reads to declared `data_roots` under project resources or user data. On this host `PI_USER_DATA_DIR` maps to the project data root. Use dedicated subdirectories without sensitive files. Absolute paths, parent traversal, links and junctions are rejected. No write or execute API is provided.
- `data.readJson('reports', 'results.json')` reads UTF-8 JSON up to 8 MiB. `data.image('catalog', 'item.png')` returns a PNG/JPEG/WebP data URL (4 MiB maximum).
- `data.openReport('reports', 'summary.txt')` displays UTF-8 TXT, MD or LOG as plain text (512 KiB maximum). On desktop, HTML and HTM reports open after confirmation in a separate WebView without SDK injection or inherited page permissions. Pop-ups and navigation to other documents are blocked. Reports can run scripts and access the network; open only trusted files.

#### Browsing reports by page

`data.list('reports')` and `data.list('reports', 'daily')` still return arrays of up to 500 entries. Pass a third argument for a paged result. Pages start at 1; `pageSize` accepts 1–500 (default 500). Entries sort newest first, then by ordinal name. `size` is in bytes (`null` for directories); `modifiedAt` is ISO 8601 UTC. Each call enumerates the current directory, not a frozen snapshot.

```js
const { items, total, hasMore } = await mfa.data.list('reports', '', { page: 1, pageSize: 50 });
for (const { name, size, modifiedAt } of items) console.log(name, size, modifiedAt);
await mfa.data.openReport('reports', 'replay.html');
```
