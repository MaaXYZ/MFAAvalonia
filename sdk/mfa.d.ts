/** MFA Pages SDK 1.0.0. Include in tsconfig or use a triple-slash reference. Wait for mfa:ready. */
declare namespace MFA {
    type Json = string | number | boolean | null | Json[] | { [key: string]: Json };
    type Permission = 'preset.read' | 'preset.apply' | 'node.read' | 'data.read' | 'task.read' | 'task.control' | 'task.write' | 'option.read' | 'option.write'
        | 'controller.read' | 'controller.control' | 'resource.read' | 'resource.control'
        | 'tasker.read' | 'preview' | 'badge' | 'messaging' | 'recognition' | 'pipeline' | 'history.read'
        | 'instance.read' | 'instance.control' | 'log.read' | 'navigation' | 'screenshot' | 'ui' | 'storage';
    type Scope = { scope?: 'page' | 'project' | 'instance' };
    type Theme = { mode: 'dark' | 'light'; colors: Record<string, string> };
    type Entry = { name: string; label: string };
    type Task = Entry & {
        id: string; enabled: boolean; supported: boolean; completed: number; total: number;
        status: 'none' | 'queued' | 'running' | 'succeeded' | 'failed' | 'stopped' | 'skipped';
    };
    type Progress = { running: boolean; current: string; total: number; completed: number; succeeded: number; failed: number };
    type Tasker = { id: string; instanceId: string; initialized: boolean; running: boolean; stopping: boolean; connected: boolean };
    type Run = { name: string; kind: 'task' | 'pipeline'; status: 'succeeded' | 'failed' | 'stopped'; time: string; durationMs: number };
    type Controller = { deviceId: string | null; name: string | null; type: string; connected: boolean; connecting: boolean; resolution: string; requiresDevice: boolean };
    type Instance = { id: string; name: string; running: boolean };
    type Log = { time: string; message: string };
    type Value = string | number | boolean | string[] | Record<string, string | number | boolean> | null;
    type Option = Entry & {
        type: 'input' | 'switch' | 'checkbox' | 'select'; value: Value; default: Value;
        active: boolean; path: string; children: Option[];
        choices: (Entry & { selected: boolean; options: string[] })[] | null; fields: (Entry & { type: string | null })[] | null;
    };
    type Message = { title?: string; message: string };
    type DataEntry = { name: string; directory: boolean; size: number | null; modifiedAt: string };
    type DirectoryPage = { items: DataEntry[]; page: number; pageSize: number; total: number; hasMore: boolean };
    type NodeEvent = { name: string; message: string; text: string | null };
    type Events = {
        'node.started': NodeEvent; 'node.completed': NodeEvent; 'node.failed': NodeEvent; 'node.focus': NodeEvent;
        'tabs.message': { from: string; data: Json }; 'preview.frame': string; 'preview.stopped': string;
        'page.show': null; 'page.hide': null; 'app.languageChanged': string; 'app.themeChanged': Theme;
        'instance.changed': string | null; 'controller.changed': string | null; 'controller.connected': null;
        'controller.disconnected': null; 'resource.changed': string; 'log.appended': Log; 'option.changed': null;
        'queue.started': Progress; 'queue.completed': Progress; 'task.progress': Progress;
        'task.changed': Task | null; 'task.started': Task; 'task.completed': Task; 'task.failed': Task; 'task.stopped': Task;
    };
    interface SDK {
        sdk: { version: string; supports(method: string): boolean };
        permissions: { list(): Permission[]; has(permission: string): boolean };
        app: {
            info(): { version: string; frameworkVersion: string | null; platform: string; architecture: string; language: string };
            project(): { name: string | null; version: string | null };
        };
        on<K extends keyof Events>(event: K, callback: (data: Events[K]) => void): () => void;
        off<K extends keyof Events>(event: K, callback: (data: Events[K]) => void): void;
        readonly theme: Theme;
        i18n: {
            readonly locale: string; readonly messages: Record<string, string>;
            t(key: string, args?: Record<string, unknown>): string; has(key: string): boolean;
            translate(container?: Element | Document): void; onChange(callback: (locale: string) => void): () => void;
        };
        status(): Promise<{ instance: string; resource: string; controller: string | null; connected: boolean; running: boolean }>;
        screenshot(): Promise<string | false>;
        node: { subscribe(names: string[] | null): Promise<boolean> };
        preset: {
            list(): Promise<(Entry & { count: number })[]>;
            get(name: string): Promise<Entry & { tasks: { name: string; enabled: boolean | null }[] }>;
            apply(name: string): Promise<boolean>;
        };
        data: {
            list(root: string, path?: string): Promise<DataEntry[]>;
            list(root: string, path: string, pagination: { page?: number; pageSize?: number }): Promise<DirectoryPage>;
            readJson(root: string, path: string): Promise<Json>;
            image(root: string, path: string): Promise<string>;
            openReport(root: string, path: string): Promise<boolean>;
        };
        tabs: {
            openTask(task: string, option?: string): Promise<boolean>;
            list(): Promise<{ id: string; label: string; selected: boolean }[]>; current(): Promise<string | null>;
            send(id: string, data: Json): Promise<boolean>; setBadge(count: number): Promise<boolean>;
            open(id: string): Promise<boolean>; home(): Promise<boolean>;
        };
        tasker: { current(): Promise<Tasker | null> };
        preview: { start(intervalMs?: number): Promise<boolean>; stop(): Promise<boolean>; frame(): Promise<string | false> };
        history: {
            list(): Promise<Run[]>;
            stats(): Promise<{ total: number; succeeded: number; failed: number; stopped: number; durationMs: number }>;
        };
        recognition: { run(name: string): Promise<false | { name: string; algorithm: string; hit: boolean; box: number[]; detail: string | null }> };
        pipeline: { run(entry: string): Promise<boolean> };
        instance: {
            create(): Promise<boolean>; close(id: string): Promise<boolean>;
            list(): Promise<(Instance & { active: boolean })[]>; current(): Promise<Instance>; switch(id: string): Promise<boolean>;
        };
        controller: {
            isConnected(): Promise<boolean>;
            list(): Promise<(Entry & { type: string; selected: boolean })[]>; current(): Promise<Controller>; status(): Promise<Controller>;
            devices(): Promise<{ id: string; name: string; selected: boolean }[]>;
            select(name: string): Promise<boolean>; selectDevice(id: string): Promise<boolean>; refresh(): Promise<boolean>;
            connect(): Promise<boolean>; reconnect(): Promise<boolean>; disconnect(): Promise<boolean>; screenshot(): Promise<string | false>;
        };
        resource: {
            list(): Promise<(Entry & { selected: boolean })[]>; current(): Promise<{ name: string }>; select(name: string): Promise<boolean>;
        };
        task: {
            list(): Promise<Task[]>; get(task: string): Promise<Task>; current(): Promise<Task | null>;
            progress(): Promise<Progress>; status(): Promise<Progress>;
            check(task: string, enabled: boolean): Promise<boolean>; checkAll(enabled: boolean): Promise<boolean>;
            reorder(tasks: string[]): Promise<boolean>; runMany(tasks: string[]): Promise<boolean>;
            run(task: string): Promise<boolean>; start(): Promise<boolean>; stop(): Promise<boolean>;
        };
        option: {
            schema(task: string): Promise<Option[]>; list(task: string): Promise<Option[]>;
            get(task: string, key: string): Promise<Value>; validate(task: string): Promise<boolean>;
            set(task: string, key: string, value: Value): Promise<boolean>;
            setMany(task: string, values: Record<string, Value>): Promise<boolean>; reset(task: string, key: string): Promise<boolean>;
        };
        log: { list(): Promise<Log[]> };
        ui: {
            toast(options: Message & { type?: 'success' | 'info' | 'warning' | 'error'; duration?: number }): Promise<boolean>;
            alert(options: Message): Promise<boolean>; confirm(options: Message): Promise<boolean>;
        };
        storage: {
            get(key: string, options?: Scope): Promise<Json>; set(key: string, value: Json, options?: Scope): Promise<boolean>;
            remove(key: string, options?: Scope): Promise<boolean>;
        };
    }
}
interface Window { mfa: MFA.SDK }
declare const mfa: MFA.SDK;
