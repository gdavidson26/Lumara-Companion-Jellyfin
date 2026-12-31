// Lumara Companion for Jellyfin
// Copyright (C) 2026 Lumara
// Licensed under the GNU General Public License v3.0 (see LICENSE).
//
// Runs another plugin's settings page inside Lumara.
//
// Jellyfin plugins bring their own settings pages: a piece of HTML plus scripts
// written against what Jellyfin's web app offers (ApiClient, Dashboard,
// LibraryMenu, emby-* form controls, page events, jQuery). This file offers the
// same names and behaviors, written from scratch, so those pages work here
// unchanged and take Lumara's look from plugin-page.css.
//
// Lumara shows PluginPage in a sandboxed frame on the same origin. The two talk
// with postMessage, always checked for origin and sender:
//   page -> Lumara: ready, title, dirty, saved, problem, leave, back
//   Lumara -> page: init (sign-in, colors)
// The sign-in arrives in a message, so it's never in an address or a log.
//
// Behavior reference: jellyfin-web 10.11 to 12.4 (viewContainer, viewManager,
// utils/dashboard, elements/emby-*) and jellyfin-apiclient 1.11.
(function () {
    'use strict';

    const root = document.getElementById('page-root');
    const tabsBar = document.getElementById('page-tabs');
    const progress = document.getElementById('page-progress');
    const toasts = document.getElementById('page-toasts');
    const framed = window.parent !== window;
    // <base> is "<server base>/web/", where Jellyfin's own web app lives, so the
    // relative addresses in plugin pages mean the same as they do there.
    const serverBase = new URL(document.baseURI).pathname.replace(/\/web\/$/, '');
    let session = null;
    let view = null;
    let loadNumber = 0;

    function tell(kind, extra) {
        if (framed) {
            window.parent.postMessage(Object.assign({ lumara: kind }, extra), location.origin);
        }
    }

    // ---------------------------------------------------------------- Text

    // Jellyfin replaces ${Key} in pages with its own translations. These are the
    // keys plugin pages use most; anything else becomes readable words.
    const WORDS = {
        Save: 'Save', ButtonSave: 'Save', ButtonCancel: 'Cancel', ButtonOk: 'OK', ButtonAdd: 'Add', Add: 'Add',
        ButtonRemove: 'Remove', Delete: 'Delete', ButtonLearnMore: 'Learn more', Help: 'Help', ButtonHelp: 'Help',
        LabelUsername: 'User name', LabelPassword: 'Password', LabelUser: 'User', LabelApiKey: 'API key',
        HeaderLibraries: 'Libraries', HeaderLibraryAccess: 'Library access',
        OptionEnableAccessToAllLibraries: 'Allow all libraries',
        LibraryAccessHelp: 'Choose the libraries to share with this user.',
        SettingsSaved: 'Settings saved', MessageAreYouSureYouWantToDeleteItem: 'Delete this?',
        HeaderConfirm: 'Confirm', ButtonRefresh: 'Refresh', ButtonEdit: 'Edit', Enabled: 'Enabled', Disabled: 'Disabled',
        Yes: 'Yes', No: 'No', None: 'None', Name: 'Name', Settings: 'Settings', General: 'General', Advanced: 'Advanced'
    };

    function translate(key) {
        if (Object.prototype.hasOwnProperty.call(WORDS, key)) {
            return WORDS[key];
        }
        const words = String(key)
            .replace(/^(Button|Label|Header|Option|Message|Title|Tab)(?=[A-Z])/, '')
            .replace(/([a-z0-9])([A-Z])/g, '$1 $2');
        return words.charAt(0).toUpperCase() + words.slice(1).toLowerCase();
    }

    function translateHtml(html) {
        // Only bare ${Word}: a page's scripts have template literals of their own.
        return html.replace(/\$\{([A-Z][A-Za-z0-9]*)\}/g, (_, key) => translate(key));
    }

    // -------------------------------------------------------------- Requests

    function authorization() {
        const part = (name, value) => `${name}="${encodeURIComponent(value)}"`;
        return 'MediaBrowser ' + [
            part('Client', session.client), part('Device', session.device), part('DeviceId', session.deviceId),
            part('Version', session.version), part('Token', session.token)
        ].join(', ');
    }

    function toQuery(params) {
        return Object.keys(params || {})
            .filter((k) => params[k] !== null && params[k] !== undefined && params[k] !== '')
            .map((k) => `${encodeURIComponent(k)}=${encodeURIComponent(params[k])}`)
            .join('&');
    }

    function onThisServer(url) {
        return new URL(url, document.baseURI).origin === location.origin;
    }

    // One request. Answers like jellyfin-apiclient does: JSON or text when that
    // was asked for (or the server says it's text), otherwise the Response.
    // A status of 400 or more rejects with the Response.
    async function send(request, includeAuthorization) {
        const headers = Object.assign({}, request.headers);
        // The sign-in only ever goes to this server.
        if (includeAuthorization !== false && onThisServer(request.url)) {
            headers.Authorization = authorization();
        }
        const type = (request.type || request.method || 'GET').toUpperCase();
        const options = { method: type, headers, credentials: 'same-origin' };
        let contentType = request.contentType;
        if (request.data !== undefined && request.data !== null && type !== 'GET') {
            const raw = typeof request.data === 'string' || request.data instanceof Blob || request.data instanceof FormData || request.data instanceof ArrayBuffer;
            options.body = raw ? request.data : toQuery(request.data);
            contentType = contentType || (raw && typeof request.data !== 'string' ? null : 'application/x-www-form-urlencoded; charset=UTF-8');
        }
        if (contentType) {
            headers['Content-Type'] = contentType;
        }
        if (request.dataType === 'json') {
            headers.accept = 'application/json';
        }
        const response = await fetch(request.url, options);
        if (response.status >= 400) {
            throw response;
        }
        if (type !== 'GET' && type !== 'HEAD') {
            tell('saved');
        }
        if (request.dataType === 'json' || headers.accept === 'application/json') {
            return response.status === 204 ? null : response.json();
        }
        if (request.dataType === 'text' || (response.headers.get('Content-Type') || '').toLowerCase().startsWith('text/')) {
            return response.text();
        }
        return response;
    }

    const get = (path, params) => send({ type: 'GET', url: ApiClient.getUrl(path, params), dataType: 'json' });
    const post = (path, params) => send({ type: 'POST', url: ApiClient.getUrl(path, params) });
    const postJson = (path, body, params) => send({
        type: 'POST', url: ApiClient.getUrl(path, params), data: JSON.stringify(body), contentType: 'application/json'
    });
    const remove = (path, params) => send({ type: 'DELETE', url: ApiClient.getUrl(path, params) });

    const ApiClient = {
        // Who and where.
        serverAddress: () => location.origin + serverBase,
        serverId: () => session.serverId,
        serverName: () => session.serverName,
        serverInfo: () => ({ Id: session.serverId, Name: session.serverName, UserId: session.userId, AccessToken: session.token }),
        accessToken: () => session.token,
        getCurrentUserId: () => session.userId,
        appName: () => session.client,
        appVersion: () => session.version,
        deviceName: () => session.device,
        deviceId: () => session.deviceId,
        isLoggedIn: () => true,
        isMinServerVersion: (version) => compareVersions(session.serverVersion, version) >= 0,
        getUrl(name, params) {
            if (!name) {
                throw new Error('Url name cannot be empty');
            }
            const query = toQuery(params);
            return ApiClient.serverAddress() + (name.startsWith('/') ? '' : '/') + name + (query ? '?' + query : '');
        },
        setRequestHeaders(headers) {
            headers.Authorization = authorization();
        },
        // Requests.
        ajax: send,
        fetch: send,
        getJSON: (url, auth) => send({ type: 'GET', url, dataType: 'json' }, auth),
        getText: (url, auth) => send({ type: 'GET', url, dataType: 'text' }, auth),
        get: (url) => send({ type: 'GET', url }),
        // Plugins and configuration.
        getPluginConfiguration: (id) => get(`Plugins/${id}/Configuration`),
        updatePluginConfiguration: (id, body) => postJson(`Plugins/${id}/Configuration`, body),
        getInstalledPlugins: () => get('Plugins'),
        getAvailablePlugins: () => get('Packages'),
        getPackageInfo: (name, guid) => get(`Packages/${encodeURIComponent(name)}`, { AssemblyGuid: guid }),
        getServerConfiguration: () => get('System/Configuration'),
        updateServerConfiguration: (body) => postJson('System/Configuration', body),
        getNamedConfiguration: (name) => get(`System/Configuration/${name}`),
        updateNamedConfiguration: (name, body) => postJson(`System/Configuration/${name}`, body),
        // System.
        getSystemInfo: () => get('System/Info'),
        getPublicSystemInfo: () => get('System/Info/Public'),
        restartServer: () => post('System/Restart'),
        shutdownServer: () => post('System/Shutdown'),
        getScheduledTasks: (options) => get('ScheduledTasks', options),
        getScheduledTask: (id) => get(`ScheduledTasks/${id}`),
        startScheduledTask: (id) => post(`ScheduledTasks/Running/${id}`),
        stopScheduledTask: (id) => remove(`ScheduledTasks/Running/${id}`),
        updateScheduledTaskTriggers: (id, triggers) => postJson(`ScheduledTasks/${id}/Triggers`, triggers),
        getSessions: (options) => get('Sessions', options),
        getDevices: (options) => get('Devices', options),
        getActivityLog: (options) => get('System/ActivityLog/Entries', options),
        getCultures: () => get('Localization/Cultures'),
        getCountries: () => get('Localization/Countries'),
        getParentalRatings: () => get('Localization/ParentalRatings'),
        // Folders on the server.
        getDrives: () => get('Environment/Drives'),
        getDirectoryContents: (path, options) => get('Environment/DirectoryContents', Object.assign({ path }, options)),
        getParentPath: (path) => send({ type: 'GET', url: ApiClient.getUrl('Environment/ParentPath', { path }), dataType: 'text' }),
        getNetworkShares: (path) => get('Environment/NetworkShares', { path }),
        // People.
        getUsers: (options) => get('Users', options),
        getPublicUsers: () => get('Users/Public'),
        getUser: (id) => get(`Users/${id || session.userId}`),
        getCurrentUser: () => get(`Users/${session.userId}`),
        updateUser: (user) => postJson('Users', user, { userId: user.Id }),
        updateUserPolicy: (id, policy) => postJson(`Users/${id}/Policy`, policy),
        updateUserConfiguration: (id, body) => postJson('Users/Configuration', body, { userId: id }),
        getUserViews: (options, id) => get('UserViews', Object.assign({ userId: id || session.userId }, options)),
        getDisplayPreferences: (id, userId, app) => get(`DisplayPreferences/${id}`, { userId, client: app }),
        updateDisplayPreferences: (id, body, userId, app) => postJson(`DisplayPreferences/${id}`, body, { userId, client: app }),
        // Libraries and items.
        getVirtualFolders: () => get('Library/VirtualFolders'),
        getMediaFolders: () => get('Library/MediaFolders'),
        getItems: (userId, options) => get('Items', Object.assign({ userId }, options)),
        getItem: (userId, id) => get(`Items/${id}`, { userId }),
        getLatestItems: (options) => get('Items/Latest', Object.assign({ userId: session.userId }, options)),
        getItemCounts: (userId) => get('Items/Counts', { userId }),
        getSeasons: (id, options) => get(`Shows/${id}/Seasons`, options),
        getEpisodes: (id, options) => get(`Shows/${id}/Episodes`, options),
        getGenres: (userId, options) => get('Genres', Object.assign({ userId }, options)),
        getStudios: (userId, options) => get('Studios', Object.assign({ userId }, options)),
        getPeople: (userId, options) => get('Persons', Object.assign({ userId }, options)),
        updateItem: (item) => postJson(`Items/${item.Id}`, item),
        deleteItem: (id) => remove(`Items/${id}`),
        refreshItem: (id, options) => post(`Items/${id}/Refresh`, options),
        refreshLibrary: () => post('Library/Refresh'),
        // Pictures.
        getImageUrl(id, options) {
            const o = Object.assign({}, options);
            const type = o.type || 'Primary';
            const index = o.index === undefined || o.index === null ? '' : `/${o.index}`;
            delete o.type;
            delete o.index;
            return ApiClient.getUrl(`Items/${id}/Images/${type}${index}`, o);
        },
        getScaledImageUrl: (id, options) => ApiClient.getImageUrl(id, options),
        getUserImageUrl: (id, options) => ApiClient.getUrl('UserImage', Object.assign({ userId: id }, options)),
        // Live messages: pages only use these to refresh sooner.
        ensureWebSocket() {},
        openWebSocket() {},
        closeWebSocket() {},
        isWebSocketOpen: () => false,
        isMessageChannelOpen: () => false,
        sendMessage() {},
        sendWebSocketMessage() {},
        reportCapabilities: () => Promise.resolve()
    };

    function compareVersions(a, b) {
        const left = String(a || '0').split('.').map(Number);
        const right = String(b || '0').split('.').map(Number);
        for (let i = 0; i < Math.max(left.length, right.length); i++) {
            const diff = (left[i] || 0) - (right[i] || 0);
            if (diff) {
                return Math.sign(diff);
            }
        }
        return 0;
    }

    // --------------------------------------------------------------- Dialogs

    const dialogs = [];

    function createDialog(options) {
        const box = document.createElement('div');
        box.className = 'dialog lm-page-dialog';
        box.setAttribute('role', 'dialog');
        box.setAttribute('aria-modal', 'true');
        box.setAttribute('data-size', (options && options.size) || 'small');
        box.removeOnClose = !options || options.removeOnClose !== false;
        return box;
    }

    // Shows a dialog over the page; the promise ends when it closes.
    function openDialog(box) {
        const shade = document.createElement('div');
        shade.className = 'dialogContainer';
        shade.appendChild(box);
        document.body.appendChild(shade);
        box.classList.remove('hide');
        const before = document.activeElement;
        box.dispatchEvent(new CustomEvent('opened', { bubbles: false }));
        shade.addEventListener('mousedown', (e) => {
            if (e.target === shade) {
                closeDialog(box);
            }
        });
        const first = box.querySelector('[autofocus], input:not([type=hidden]), select, textarea, button, a[href]');
        if (first) {
            first.focus();
        }
        return new Promise((resolve) => {
            dialogs.push({ box, shade, before, resolve });
        });
    }

    function closeDialog(box) {
        const at = dialogs.findIndex((d) => d.box === box);
        if (at < 0) {
            return;
        }
        const [d] = dialogs.splice(at, 1);
        box.dispatchEvent(new CustomEvent('closing', { bubbles: false }));
        d.shade.remove();
        if (!box.removeOnClose) {
            box.classList.add('hide');
        }
        box.dispatchEvent(new CustomEvent('close', { bubbles: false }));
        if (d.before && d.before.isConnected) {
            d.before.focus();
        }
        d.resolve({ element: box, closedByBack: false });
    }

    // A question or notice. `text` may be a message from the server: shown as text.
    function ask({ title, text, confirm }) {
        const box = createDialog({ size: 'small' });
        const add = (tag, className, content) => {
            const e = document.createElement(tag);
            e.className = className;
            e.textContent = content;
            box.appendChild(e);
            return e;
        };
        if (title) {
            add('h2', 'lm-page-dialog-title', title);
        }
        const plain = document.createElement('div');
        plain.textContent = String(text || '').replace(/<br\s*\/?>/gi, '\n');
        add('p', 'lm-page-dialog-text', plain.textContent);
        const row = add('div', 'lm-page-dialog-actions', '');
        let answer = false;
        const button = (label, value, primary) => {
            const b = document.createElement('button');
            b.type = 'button';
            b.className = primary ? 'emby-button raised button-submit' : 'emby-button raised button-cancel';
            b.textContent = label;
            b.addEventListener('click', () => {
                answer = value;
                closeDialog(box);
            });
            row.appendChild(b);
        };
        button('OK', true, true);
        if (confirm) {
            button('Cancel', false, false);
        }
        return openDialog(box).then(() => answer);
    }

    function toast(text) {
        const e = document.createElement('div');
        e.className = 'lm-page-toast';
        e.textContent = typeof text === 'string' ? text : (text && text.text) || '';
        toasts.appendChild(e);
        setTimeout(() => e.classList.add('lm-page-toast-out'), 3600);
        setTimeout(() => e.remove(), 4000);
    }

    const loading = {
        show() {
            progress.setAttribute('data-on', 'true');
        },
        hide() {
            progress.setAttribute('data-on', 'false');
        }
    };

    // Picks a folder (or file) on the server's disk.
    class DirectoryBrowser {
        show(options) {
            const o = Object.assign({ includeDirectories: true, includeFiles: false }, options);
            const box = createDialog({ size: 'medium' });
            this.box = box;
            box.innerHTML = '<h2 class="lm-page-dialog-title"></h2><p class="fieldDescription"></p>'
                + '<div class="lm-page-folder-line"><input class="emby-input" type="text" aria-label="Folder" autofocus><button type="button" class="emby-button raised lm-page-folder-up">Up</button></div>'
                + '<div class="lm-page-folders" role="listbox"></div>'
                + '<div class="lm-page-dialog-actions"><button type="button" class="emby-button raised button-submit">Choose</button><button type="button" class="emby-button raised button-cancel">Cancel</button></div>';
            const [title, note] = [box.querySelector('h2'), box.querySelector('p')];
            title.textContent = o.header || (o.includeFiles ? 'Choose a file' : 'Choose a folder');
            note.textContent = o.instruction || '';
            const input = box.querySelector('input');
            const list = box.querySelector('.lm-page-folders');
            const open = async (path) => {
                try {
                    const items = path
                        ? await ApiClient.getDirectoryContents(path, { includeDirectories: true, includeFiles: !!o.includeFiles })
                        : await ApiClient.getDrives();
                    input.value = path || '';
                    list.textContent = '';
                    items.forEach((item) => {
                        const b = document.createElement('button');
                        b.type = 'button';
                        b.className = 'lm-page-folder';
                        b.setAttribute('role', 'option');
                        b.textContent = item.Name || item.Path;
                        b.addEventListener('click', () => {
                            if (item.Type === 'File') {
                                input.value = item.Path;
                            } else {
                                open(item.Path);
                            }
                        });
                        list.appendChild(b);
                    });
                } catch (_) {
                    toast('That folder can\'t be opened.');
                }
            };
            box.querySelector('.lm-page-folder-up').addEventListener('click', async () => {
                const parent = input.value ? await ApiClient.getParentPath(input.value).catch(() => '') : '';
                let path = parent || '';
                try {
                    path = JSON.parse(path) || '';
                } catch (_) {
                    // Already plain text.
                }
                open(path);
            });
            input.addEventListener('change', () => open(input.value));
            box.querySelector('.button-submit').addEventListener('click', async () => {
                const path = input.value.trim();
                if (!path) {
                    return;
                }
                try {
                    if (o.validateWriteable) {
                        await postJson('Environment/ValidatePath', { ValidateWriteable: true, Path: path });
                    }
                    if (o.callback) {
                        o.callback(path, '');
                    }
                } catch (_) {
                    ask({ title: 'Folder', text: 'The server can\'t write to that folder.' });
                }
            });
            box.querySelector('.button-cancel').addEventListener('click', () => closeDialog(box));
            open(o.path || '');
            openDialog(box);
        }

        close() {
            closeDialog(this.box);
        }
    }

    const pad = (n) => String(n).padStart(2, '0');
    const asDate = (d) => (d instanceof Date ? d : new Date(d));
    const datetime = {
        parseISO8601Date: (s) => new Date(s),
        toLocaleString: (d, o) => asDate(d).toLocaleString(undefined, o),
        toLocaleDateString: (d, o) => asDate(d).toLocaleDateString(undefined, o),
        toLocaleTimeString: (d, o) => asDate(d).toLocaleTimeString(undefined, o),
        getDisplayDate: (d) => asDate(d).toLocaleDateString(),
        getDisplayTime: (d) => asDate(d).toLocaleTimeString(undefined, { hour: 'numeric', minute: '2-digit' }),
        getDisplayDateTime: (d) => asDate(d).toLocaleString(),
        getDisplayRunningTime(ticks) {
            const s = Math.floor(ticks / 10000000);
            const h = Math.floor(s / 3600);
            const m = Math.floor(s / 60) % 60;
            return h ? `${h}:${pad(m)}:${pad(s % 60)}` : `${m}:${pad(s % 60)}`;
        }
    };

    const dialogHelper = { createDialog, open: openDialog, close: closeDialog };

    const Dashboard = {
        alert(options) {
            if (typeof options === 'string') {
                toast(options);
                return;
            }
            ask({ title: options.title || '', text: options.message }).then(options.callback || (() => {}));
        },
        confirm(message, title, callback) {
            ask({ title, text: message, confirm: true }).then(callback);
        },
        showLoadingMsg: loading.show,
        hideLoadingMsg: loading.hide,
        processPluginConfigurationUpdateResult() {
            loading.hide();
            toast('Settings saved');
        },
        processServerConfigurationUpdateResult() {
            loading.hide();
            toast('Settings saved');
        },
        processErrorResponse(response) {
            loading.hide();
            const status = response && response.status ? ` (${response.status})` : '';
            ask({ title: 'That didn\'t work', text: (response && response.statusText) || `The server refused the change${status}.` });
        },
        getPluginUrl: (name) => 'configurationpage?name=' + encodeURIComponent(name),
        getConfigurationPageUrl: (name) => 'configurationpage?name=' + encodeURIComponent(name),
        getConfigurationResourceUrl: (name) => ApiClient.getUrl('web/ConfigurationPage', { name }),
        getCurrentUser: () => ApiClient.getCurrentUser(),
        getCurrentUserId: () => session.userId,
        serverAddress: () => Promise.resolve(ApiClient.serverAddress()),
        navigate: (url) => {
            go(url);
            return Promise.resolve();
        },
        capabilities: () => ({}),
        logout() {},
        selectServer() {},
        onServerChanged() {},
        setBackdropTransparency() {},
        datetime,
        dialogHelper,
        DirectoryBrowser,
        itemIdentifier: {}
    };

    // The tabs a plugin with several pages shows at the top.
    const LibraryMenu = {
        setTabs(type, selected, builder) {
            tabsBar.textContent = '';
            const items = type && builder ? builder() : [];
            tabsBar.hidden = items.length < 2;
            items.forEach((item, i) => {
                const a = document.createElement('a');
                a.className = 'lm-page-tab';
                a.href = item.href;
                a.textContent = item.name;
                if (i === selected) {
                    a.setAttribute('aria-current', 'page');
                }
                tabsBar.appendChild(a);
            });
        },
        setTitle: (text) => tell('title', { title: String(text || '').slice(0, 120) }),
        setDefaultTitle() {},
        setTransparentMenu() {}
    };

    // ---------------------------------------------------------- Event helpers

    // Jellyfin's Events: named events on any object.
    const Events = {
        on(target, name, fn) {
            target._callbacks = target._callbacks || {};
            (target._callbacks[name] = target._callbacks[name] || []).push(fn);
        },
        off(target, name, fn) {
            const list = target._callbacks && target._callbacks[name];
            if (list) {
                target._callbacks[name] = list.filter((f) => f !== fn);
            }
        },
        trigger(target, name, args) {
            ((target._callbacks && target._callbacks[name]) || []).slice()
                .forEach((fn) => fn.apply(target, [{ type: name }].concat(args || [])));
        }
    };

    // The part of jQuery that settings pages use. Not the whole library: pages
    // that need more say so through the "problem" message.
    function $(what) {
        if (typeof what === 'function') {
            Promise.resolve().then(what);
            return new Query([]);
        }
        if (what instanceof Query) {
            return what;
        }
        if (typeof what === 'string') {
            if (what.trim().startsWith('<')) {
                const holder = document.createElement('div');
                holder.innerHTML = what.trim();
                return new Query(Array.from(holder.childNodes));
            }
            return new Query(find(document, what));
        }
        if (!what) {
            return new Query([]);
        }
        return new Query(what.nodeType || what === window ? [what] : Array.from(what));
    }

    // querySelectorAll, plus jQuery's :checked/:selected style extras and :visible.
    function find(scope, selector) {
        const visible = /:visible/.test(selector);
        const css = selector.replace(/:visible/g, '').replace(/:(text|checkbox|radio|password)\b/g, '[type=$1]').replace(/:selected/g, ':checked');
        const list = Array.from(scope.querySelectorAll(css || '*'));
        return visible ? list.filter((e) => e.offsetParent !== null) : list;
    }

    class Query {
        constructor(list) {
            this.length = list.length;
            list.forEach((e, i) => {
                this[i] = e;
            });
        }

        [Symbol.iterator]() {
            return Array.from(this)[Symbol.iterator]();
        }

        list() {
            return Array.prototype.slice.call(this);
        }

        each(fn) {
            this.list().forEach((e, i) => fn.call(e, i, e));
            return this;
        }

        map(fn) {
            return new Query(this.list().map((e, i) => fn.call(e, i, e)).filter((v) => v !== null && v !== undefined));
        }

        toArray() {
            return this.list();
        }

        get(i) {
            return i === undefined ? this.list() : this[i < 0 ? this.length + i : i];
        }

        eq(i) {
            const e = this.get(i);
            return new Query(e ? [e] : []);
        }

        first() {
            return this.eq(0);
        }

        last() {
            return this.eq(-1);
        }

        find(selector) {
            return new Query(Array.from(new Set(this.list().flatMap((e) => find(e, selector)))));
        }

        filter(test) {
            return new Query(this.list().filter((e, i) => (typeof test === 'function' ? test.call(e, i, e) : e.matches(test))));
        }

        not(selector) {
            return new Query(this.list().filter((e) => !e.matches(selector)));
        }

        is(selector) {
            return this.list().some((e) => (selector === ':checked' ? e.checked || e.selected : selector === ':visible' ? e.offsetParent !== null : e.matches(selector)));
        }

        closest(selector) {
            return new Query(Array.from(new Set(this.list().map((e) => e.closest(selector)).filter(Boolean))));
        }

        parent() {
            return new Query(Array.from(new Set(this.list().map((e) => e.parentElement).filter(Boolean))));
        }

        parents(selector) {
            const found = [];
            this.list().forEach((e) => {
                for (let p = e.parentElement; p; p = p.parentElement) {
                    if (!selector || p.matches(selector)) {
                        found.push(p);
                    }
                }
            });
            return new Query(Array.from(new Set(found)));
        }

        children(selector) {
            return new Query(this.list().flatMap((e) => Array.from(e.children)).filter((e) => !selector || e.matches(selector)));
        }

        siblings(selector) {
            return new Query(this.list().flatMap((e) => Array.from(e.parentElement ? e.parentElement.children : []).filter((s) => s !== e && (!selector || s.matches(selector)))));
        }

        on(names, selector, handler) {
            const delegated = typeof selector === 'string';
            const fn = delegated ? handler : selector;
            return this.each((_, e) => names.split(/\s+/).forEach((full) => {
                const name = full.split('.')[0];
                const listener = (event) => {
                    const self = delegated ? event.target.closest && event.target.closest(selector) : e;
                    if (!self || !(e === window || e === document || e.contains(self))) {
                        return;
                    }
                    if (fn.call(self, event, event.detail) === false) {
                        event.preventDefault();
                        event.stopPropagation();
                    }
                };
                e.addEventListener(name, listener);
                (e._listeners = e._listeners || []).push({ full, name, fn, listener });
            }));
        }

        one(names, fn) {
            return this.each((_, e) => names.split(/\s+/).forEach((n) => e.addEventListener(n, fn, { once: true })));
        }

        off(names, selector, handler) {
            const fn = typeof selector === 'function' ? selector : handler;
            return this.each((_, e) => {
                e._listeners = (e._listeners || []).filter((l) => {
                    const hit = !names || names.split(/\s+/).some((n) => l.full === n || l.name === n || (n.startsWith('.') && l.full.endsWith(n)));
                    if (hit && (!fn || l.fn === fn)) {
                        e.removeEventListener(l.name, l.listener);
                        return false;
                    }
                    return true;
                });
            });
        }

        trigger(name, detail) {
            return this.each((_, e) => {
                if (name === 'click' || name === 'focus' || name === 'blur') {
                    e[name]();
                } else {
                    e.dispatchEvent(new CustomEvent(name, { bubbles: true, cancelable: true, detail }));
                }
            });
        }

        click(fn) {
            return fn ? this.on('click', fn) : this.trigger('click');
        }

        change(fn) {
            return fn ? this.on('change', fn) : this.trigger('change');
        }

        submit(fn) {
            return fn ? this.on('submit', fn) : this.trigger('submit');
        }

        ready(fn) {
            Promise.resolve().then(fn);
            return this;
        }

        val(value) {
            if (value === undefined) {
                const e = this[0];
                if (!e) {
                    return undefined;
                }
                return e.multiple ? Array.from(e.selectedOptions).map((o) => o.value) : e.value;
            }
            return this.each((_, e) => {
                if (e.multiple && Array.isArray(value)) {
                    Array.from(e.options).forEach((o) => {
                        o.selected = value.map(String).includes(o.value);
                    });
                } else {
                    e.value = value === null ? '' : value;
                }
            });
        }

        // jQuery Mobile's shorthand for checkboxes, still used by old pages.
        checked(value) {
            return value === undefined ? !!(this[0] && this[0].checked) : this.prop('checked', value);
        }

        selectmenu() {
            return this;
        }

        checkboxradio() {
            return this;
        }

        prop(name, value) {
            if (typeof name === 'object') {
                Object.keys(name).forEach((k) => this.prop(k, name[k]));
                return this;
            }
            return value === undefined ? this[0] && this[0][name] : this.each((_, e) => {
                e[name] = value;
            });
        }

        attr(name, value) {
            if (typeof name === 'object') {
                Object.keys(name).forEach((k) => this.attr(k, name[k]));
                return this;
            }
            if (value === undefined) {
                const v = this[0] && this[0].getAttribute(name);
                return v === null ? undefined : v;
            }
            return this.each((_, e) => (value === null ? e.removeAttribute(name) : e.setAttribute(name, value)));
        }

        removeAttr(name) {
            return this.each((_, e) => e.removeAttribute(name));
        }

        data(name, value) {
            const store = (e) => (e._data = e._data || {});
            if (value !== undefined) {
                return this.each((_, e) => {
                    store(e)[name] = value;
                });
            }
            const e = this[0];
            return e && (name in store(e) ? store(e)[name] : e.dataset && e.dataset[name.replace(/-([a-z])/g, (_, c) => c.toUpperCase())]);
        }

        text(value) {
            return value === undefined ? this.list().map((e) => e.textContent).join('') : this.each((_, e) => {
                e.textContent = value;
            });
        }

        html(value) {
            if (value === undefined) {
                return this[0] && this[0].innerHTML;
            }
            return this.each((_, e) => {
                e.innerHTML = '';
                $(e).append(value);
            });
        }

        put(content, place) {
            return this.each((i, e) => {
                const nodes = typeof content === 'string' ? fragment(content) : $(content).list().map((n) => (i < this.length - 1 ? n.cloneNode(true) : n));
                place(e, nodes);
            });
        }

        append(content) {
            return this.put(content, (e, nodes) => e.append(...nodes));
        }

        prepend(content) {
            return this.put(content, (e, nodes) => e.prepend(...nodes));
        }

        before(content) {
            return this.put(content, (e, nodes) => e.before(...nodes));
        }

        after(content) {
            return this.put(content, (e, nodes) => e.after(...nodes));
        }

        appendTo(target) {
            $(target).append(this);
            return this;
        }

        remove() {
            return this.each((_, e) => e.remove());
        }

        empty() {
            return this.text('');
        }

        addClass(names) {
            return this.each((_, e) => e.classList.add(...names.split(/\s+/).filter(Boolean)));
        }

        removeClass(names) {
            return this.each((_, e) => (names ? e.classList.remove(...names.split(/\s+/).filter(Boolean)) : e.removeAttribute('class')));
        }

        toggleClass(name, on) {
            return this.each((_, e) => e.classList.toggle(name, on));
        }

        hasClass(name) {
            return this.list().some((e) => e.classList.contains(name));
        }

        css(name, value) {
            if (typeof name === 'object') {
                return this.each((_, e) => Object.assign(e.style, name));
            }
            return value === undefined ? this[0] && getComputedStyle(this[0]).getPropertyValue(name) : this.each((_, e) => e.style.setProperty(name, value));
        }

        show() {
            return this.each((_, e) => {
                e.classList.remove('hide');
                e.style.display = '';
                if (getComputedStyle(e).display === 'none') {
                    e.style.display = 'block';
                }
            });
        }

        hide() {
            return this.css('display', 'none');
        }

        toggle(on) {
            return this.each((_, e) => {
                const show = on === undefined ? getComputedStyle(e).display === 'none' : on;
                $(e)[show ? 'show' : 'hide']();
            });
        }

        serializeArray() {
            return this[0] ? Array.from(new FormData(this[0])).map(([name, value]) => ({ name, value })) : [];
        }
    }

    function fragment(html) {
        const holder = document.createElement('template');
        holder.innerHTML = html;
        return Array.from(holder.content.childNodes);
    }

    $.fn = Query.prototype;
    $.each = (list, fn) => {
        if (Array.isArray(list) || (list && typeof list.length === 'number')) {
            Array.from(list).forEach((v, i) => fn.call(v, i, v));
        } else {
            Object.keys(list || {}).forEach((k) => fn.call(list[k], k, list[k]));
        }
        return list;
    };
    $.map = (list, fn) => Array.from(list || []).map((v, i) => fn(v, i)).filter((v) => v !== null && v !== undefined);
    $.grep = (list, fn) => Array.from(list || []).filter(fn);
    $.inArray = (value, list) => Array.from(list || []).indexOf(value);
    $.isArray = Array.isArray;
    $.trim = (s) => String(s === null || s === undefined ? '' : s).trim();
    $.extend = (...args) => Object.assign(...args.filter((a) => typeof a !== 'boolean'));
    $.param = toQuery;
    $.ajax = (options) => send(Object.assign({}, options, { url: options.url }));
    $.getJSON = (url) => ApiClient.getJSON(url);
    $.mobile = {};

    // --------------------------------------------------------- Form controls

    // Simple line icons for the Material names plugin pages use.
    const ICONS = {
        check: 'M5 12.5l4.5 4.5L19 7.5', done: 'M5 12.5l4.5 4.5L19 7.5', add: 'M12 5v14M5 12h14', remove: 'M5 12h14',
        close: 'M6 6l12 12M18 6L6 18', clear: 'M6 6l12 12M18 6L6 18', cancel: 'M6 6l12 12M18 6L6 18',
        delete: 'M5 7h14M10 7V4.5h4V7M7 7l1 12.5h8L17 7', edit: 'M5 19l1-4L16.5 4.5l3 3L9 18z', mode_edit: 'M5 19l1-4L16.5 4.5l3 3L9 18z',
        keyboard_arrow_up: 'M6 15l6-6 6 6', expand_less: 'M6 15l6-6 6 6', arrow_upward: 'M12 19V5M6 11l6-6 6 6',
        keyboard_arrow_down: 'M6 9l6 6 6-6', expand_more: 'M6 9l6 6 6-6', arrow_downward: 'M12 5v14M6 13l6 6 6-6', arrow_drop_down: 'M7 10l5 5 5-5',
        keyboard_arrow_left: 'M15 6l-6 6 6 6', chevron_left: 'M15 6l-6 6 6 6', arrow_back: 'M19 12H5M11 6l-6 6 6 6',
        keyboard_arrow_right: 'M9 6l6 6-6 6', chevron_right: 'M9 6l6 6-6 6', arrow_forward: 'M5 12h14M13 6l6 6-6 6',
        search: 'M11 5a6 6 0 1 0 0 12 6 6 0 0 0 0-12M15.5 15.5L20 20', refresh: 'M19 12a7 7 0 1 1-2-5M19 4v4h-4', sync: 'M19 12a7 7 0 1 1-2-5M19 4v4h-4', autorenew: 'M19 12a7 7 0 1 1-2-5M19 4v4h-4',
        info: 'M12 4a8 8 0 1 0 0 16 8 8 0 0 0 0-16M12 11v5M12 8v.5', help: 'M12 4a8 8 0 1 0 0 16 8 8 0 0 0 0-16M9.7 9.8a2.4 2.4 0 1 1 3.3 2.2c-.7.3-1 .8-1 1.5M12 16.3v.4',
        warning: 'M12 4.5L3.5 19h17zM12 10v4.5M12 16.8v.3', error: 'M12 4a8 8 0 1 0 0 16 8 8 0 0 0 0-16M12 8v5M12 15.7v.4',
        folder: 'M4 6.5h5.5l2 2H20V18H4z', home: 'M4.5 11L12 4.5 19.5 11v8.5h-15z', settings: 'M4 7h9M17 7h3M4 17h3M11 17h9M15 4.8v4.4M9 14.8v4.4',
        save: 'M5 5h11l3 3v11H5zM8 5v5h7V5M8 19v-5h8v5', open_in_new: 'M10 6H5v13h13v-5M13 5h6v6M19 5l-8 8', launch: 'M10 6H5v13h13v-5M13 5h6v6M19 5l-8 8',
        play_arrow: 'M8 5.5v13l10.5-6.5z', stop: 'M7 7h10v10H7z', download: 'M12 4v11M7 10.5l5 5 5-5M5 19.5h14', file_download: 'M12 4v11M7 10.5l5 5 5-5M5 19.5h14', upload: 'M12 16V5M7 9.5l5-5 5 5M5 19.5h14',
        content_copy: 'M8 8h11v11H8zM5 15V5h10', visibility: 'M3 12s3.5-6 9-6 9 6 9 6-3.5 6-9 6-9-6-9-6M12 9.5a2.5 2.5 0 1 0 0 5 2.5 2.5 0 0 0 0-5', visibility_off: 'M3 12s3.5-6 9-6 9 6 9 6-3.5 6-9 6-9-6-9-6M5 19L19 5',
        remove_circle: 'M12 4a8 8 0 1 0 0 16 8 8 0 0 0 0-16M8.5 12h7', add_circle: 'M12 4a8 8 0 1 0 0 16 8 8 0 0 0 0-16M8.5 12h7M12 8.5v7', check_circle: 'M12 4a8 8 0 1 0 0 16 8 8 0 0 0 0-16M8.5 12.2l2.4 2.4 4.6-4.8',
        person: 'M12 5a3.5 3.5 0 1 0 0 7 3.5 3.5 0 0 0 0-7M5 19.5c.6-3.4 3.4-5 7-5s6.400 1.600 7 5', lock: 'M6 11h12v8.500H6zM8.500 11V8a3.500 3.500 0 0 1 7 0v3', star: 'M12 4.500l2.300 4.900 5.200.7-3.800 3.700.9 5.300L12 16.600 7.400 19.100l.9-5.300L4.500 10.100l5.200-.7z',
        more_vert: 'M12 6v.1M12 12v.1M12 18v.1', menu: 'M4 7h16M4 12h16M4 17h16', drag_handle: 'M5 10h14M5 14h14', drag_indicator: 'M5 10h14M5 14h14'
    };

    function drawIcon(e) {
        if (e.dataset.lmIcon) {
            return;
        }
        const words = (e.textContent.trim() + ' ' + e.className).split(/\s+/);
        const name = words.find((w) => ICONS[w]);
        const path = ICONS[name] || 'M12 11.900v.2';
        e.dataset.lmIcon = name || 'other';
        e.innerHTML = `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${path}"/></svg>`;
    }

    let nextId = 0;

    function labelled(e, className) {
        e.id = e.id || `lm-field-${nextId++}`;
        const label = document.createElement('label');
        label.className = className;
        label.htmlFor = e.id;
        label.textContent = e.getAttribute('label') || '';
        label.hidden = !label.textContent;
        e.parentNode.insertBefore(label, e);
        e.labelElement = label;
        const setLabel = (text) => {
            label.textContent = text;
            label.hidden = !text;
        };
        e.label = setLabel;
        e.setLabel = setLabel;
    }

    const UPGRADES = {
        'emby-input'(e) {
            if (!e.classList.contains('emby-input')) {
                e.classList.add('emby-input');
                labelled(e, 'inputLabel');
            }
            if (e.type === 'password' && !e.hasAttribute('autocomplete')) {
                e.setAttribute('autocomplete', 'new-password');
            }
        },
        'emby-textarea'(e) {
            if (!e.classList.contains('emby-textarea')) {
                e.classList.add('emby-textarea');
                labelled(e, 'textareaLabel');
            }
        },
        'emby-select'(e) {
            if (!e.classList.contains('emby-select')) {
                e.classList.add('emby-select');
                labelled(e, 'selectLabel');
            }
        },
        'emby-checkbox'(e) {
            if (e.getAttribute('data-embycheckbox') === 'true') {
                return;
            }
            e.setAttribute('data-embycheckbox', 'true');
            e.classList.add('emby-checkbox');
            if (e.parentNode) {
                e.parentNode.classList.add('emby-checkbox-label');
                const text = e.parentNode.querySelector('span');
                if (text) {
                    text.classList.add('checkboxLabel');
                }
            }
            // Enter flips it, as Space does, instead of sending the form.
            e.addEventListener('keydown', (event) => {
                if (event.key === 'Enter') {
                    event.preventDefault();
                    e.click();
                }
            });
        },
        'emby-toggle': (e) => UPGRADES['emby-checkbox'](e),
        'emby-radio'(e) {
            e.classList.add('emby-radio');
            if (e.parentNode) {
                e.parentNode.classList.add('radio-label');
            }
        },
        'emby-slider'(e) {
            e.classList.add('emby-slider');
        },
        'emby-button': (e) => e.classList.add('emby-button'),
        'emby-linkbutton': (e) => e.classList.add('emby-button', 'emby-linkbutton'),
        'paper-icon-button-light': (e) => e.classList.add('paper-icon-button-light'),
        'emby-collapse'(e) {
            const content = e.querySelector('.collapseContent');
            if (!content || e.dataset.lmCollapse) {
                return;
            }
            e.dataset.lmCollapse = 'true';
            const button = document.createElement('button');
            button.type = 'button';
            button.className = 'emby-collapsible-button';
            const title = document.createElement('span');
            title.className = 'emby-collapsible-title';
            title.textContent = e.getAttribute('title') || '';
            const arrow = document.createElement('span');
            arrow.className = 'material-icons expand_more';
            button.append(title, arrow);
            e.removeAttribute('title');
            e.insertBefore(button, e.firstChild);
            const set = (open) => {
                content.expanded = open;
                content.classList.toggle('hide', !open);
                button.setAttribute('aria-expanded', String(open));
            };
            button.addEventListener('click', () => set(!content.expanded));
            set(e.getAttribute('data-expanded') === 'true');
        },
        'emby-tabs'(e) {
            if (e.dataset.lmTabs) {
                return;
            }
            e.dataset.lmTabs = 'true';
            let current = -1;
            const buttons = () => Array.from(e.querySelectorAll('.emby-tab-button'));
            const select = (i) => {
                const detail = { selectedTabIndex: i, previousIndex: current < 0 ? null : current };
                e.dispatchEvent(new CustomEvent('beforetabchange', { detail }));
                buttons().forEach((b, n) => b.classList.toggle('emby-tab-button-active', n === i));
                current = i;
                e.dispatchEvent(new CustomEvent('tabchange', { detail }));
            };
            e.selectedIndex = (i) => (i === undefined ? current : select(i));
            e.addEventListener('click', (event) => {
                const b = event.target.closest('.emby-tab-button');
                if (b) {
                    select(buttons().indexOf(b));
                }
            });
            current = buttons().findIndex((b) => b.classList.contains('emby-tab-button-active'));
        }
    };

    function upgrade(scope) {
        if (scope.nodeType !== 1) {
            return;
        }
        const each = (selector, fn) => {
            if (scope.matches(selector)) {
                fn(scope);
            }
            scope.querySelectorAll(selector).forEach(fn);
        };
        each('[is]', (e) => {
            const fn = UPGRADES[e.getAttribute('is')];
            if (fn) {
                fn(e);
            }
        });
        each('.material-icons, .md-icon', drawIcon);
        // A page can't open another window that reaches back into this one.
        each('a[target="_blank"]', (e) => e.setAttribute('rel', 'noopener noreferrer'));
    }

    new MutationObserver((changes) => changes.forEach((c) => c.addedNodes.forEach(upgrade)))
        .observe(document.body, { childList: true, subtree: true });

    // ----------------------------------------------------------------- Pages

    // "#/configurationpage?name=X", "configurationpage?name=X", "/web/index.html#/..."
    // all mean the same route.
    function routeOf(url) {
        const text = String(url || '');
        const hash = text.indexOf('#');
        const route = hash >= 0 ? text.slice(hash + 1) : text.replace(location.origin, '').replace(serverBase + '/web/', '');
        return route.replace(/^!?\/*/, '').replace(/^web\//, '');
    }

    function go(url) {
        const route = routeOf(url);
        if (/^configurationpage\?/i.test(route)) {
            const next = '#/' + route;
            if (location.hash === next) {
                load();
            } else {
                location.hash = next;
            }
            return;
        }
        // Somewhere else in the web app: Lumara decides where that is.
        tell('leave', { route: route.slice(0, 300) });
    }

    window.addEventListener('hashchange', () => {
        if (session && /^configurationpage\?/i.test(routeOf(location.hash))) {
            load();
        }
    });

    document.addEventListener('click', (event) => {
        const a = event.target.closest && event.target.closest('a[href]');
        if (!a || event.defaultPrevented || a.target === '_blank' || a.hasAttribute('download')) {
            return;
        }
        const href = a.getAttribute('href');
        if (/^(javascript|mailto|blob|data):/i.test(href)) {
            return;
        }
        event.preventDefault();
        if (href.startsWith('#') && !href.startsWith('#/') && !href.startsWith('#!')) {
            const target = href.length > 1 && document.getElementById(href.slice(1));
            if (target) {
                target.scrollIntoView({ block: 'start' });
            }
        } else if (onThisServer(a.href)) {
            go(href);
        } else {
            window.open(a.href, '_blank', 'noopener');
        }
    });

    function fire(target, name, detail) {
        // Jellyfin sends both sets of names: view* and the older page*.
        [name, name.replace('view', 'page')].forEach((n) => {
            target.dispatchEvent(new CustomEvent(n, { bubbles: true, cancelable: false, detail }));
        });
    }

    // Scripts that arrive through innerHTML don't run. Put each back as a new
    // element, in order, waiting for the ones that load a file.
    async function runScripts(scope) {
        for (const old of Array.from(scope.querySelectorAll('script'))) {
            const type = (old.getAttribute('type') || '').toLowerCase();
            if (type && !/javascript|module/.test(type)) {
                continue;
            }
            const script = document.createElement('script');
            Array.from(old.attributes).forEach((a) => script.setAttribute(a.name, a.value));
            script.async = false;
            script.textContent = old.textContent;
            const waits = script.src || type === 'module';
            const done = waits && new Promise((resolve) => {
                script.addEventListener('load', resolve);
                script.addEventListener('error', () => {
                    problem(`A script of this page didn't load: ${script.src}`);
                    resolve();
                });
            });
            old.replaceWith(script);
            await done;
        }
    }

    async function load() {
        const number = ++loadNumber;
        const route = routeOf(location.hash);
        const params = Object.fromEntries(new URLSearchParams(route.slice(route.indexOf('?') + 1)));
        const name = Object.keys(params).find((k) => k.toLowerCase() === 'name');
        if (view) {
            fire(view, 'viewbeforehide', {});
            fire(view, 'viewhide', {});
            fire(view, 'viewdestroy', {});
            view.remove();
            view = null;
        }
        dialogs.slice().forEach((d) => closeDialog(d.box));
        LibraryMenu.setTabs(null);
        loading.show();
        let html;
        try {
            html = await send({ type: 'GET', url: ApiClient.getUrl('web/ConfigurationPage', { name: params[name] }), dataType: 'text' });
        } catch (_) {
            loading.hide();
            tell('failed');
            return;
        }
        if (number !== loadNumber) {
            return;
        }
        // Jellyfin's older convention hid scripts in comments; it puts them back too.
        html = translateHtml(html).split('<!--<script').join('<script').split('</script>-->').join('</script>');
        const holder = document.createElement('div');
        holder.innerHTML = html;
        view = holder.querySelector('div[data-role="page"]') || holder;
        view.classList.add('mainAnimatedPage');
        root.textContent = '';
        root.appendChild(view);
        upgrade(view);
        window.scrollTo(0, 0);
        const detail = { type: view.getAttribute('data-type'), properties: [], params, isRestored: false, options: {} };
        let controller = null;
        try {
            await runScripts(view);
            const wanted = view.getAttribute('data-controller');
            if (wanted) {
                const file = wanted.replace(/^__plugin\//, '');
                controller = await import(ApiClient.getUrl('web/' + Dashboard.getPluginUrl(file)));
            }
        } catch (e) {
            problem(e && e.message);
        }
        if (number !== loadNumber) {
            return;
        }
        loading.hide();
        const Make = controller && (typeof controller.default === 'function' ? controller.default : controller);
        try {
            if (typeof Make === 'function') {
                // Pages export either a class or a plain function.
                new Make(view, params);
            }
        } catch (e) {
            problem(e && e.message);
        }
        fire(view, 'viewinit', detail);
        fire(view, 'viewbeforeshow', detail);
        fire(view, 'viewshow', detail);
        tell('shown');
    }

    // Something in the page didn't work here. Lumara then offers the page in
    // Jellyfin's own dashboard.
    function problem(message) {
        tell('problem', { message: String(message || '').slice(0, 300) });
    }

    window.addEventListener('error', (e) => problem(e.message));
    window.addEventListener('unhandledrejection', (e) => {
        if (!(e.reason instanceof Response)) {
            problem(e.reason && e.reason.message);
        }
    });

    // Lumara asks before leaving a page with changes that weren't saved.
    ['input', 'change'].forEach((name) => root.addEventListener(name, (e) => {
        if (e.isTrusted) {
            tell('dirty');
        }
    }));

    document.addEventListener('keydown', (e) => {
        if (e.key !== 'Escape' || e.defaultPrevented) {
            return;
        }
        e.preventDefault();
        if (dialogs.length) {
            closeDialog(dialogs[dialogs.length - 1].box);
        } else {
            tell('back');
        }
    });

    // ----------------------------------------------------------- What pages see

    const modules = { loading, toast, dialogHelper, jQuery: $, jquery: $, globalize: { translate }, events: Events, datetime };
    Object.assign(window, {
        ApiClient, Dashboard, LibraryMenu, Events, $, jQuery: $,
        Loading: loading, loading,
        Globalize: { translate, translateHtml },
        globalize: { translate, translateHtml },
        Emby: { Page: { show: go, back: () => tell('back'), showSettings() {} } },
        ServerConnections: { currentApiClient: () => ApiClient, getApiClient: () => ApiClient, getCurrentApiClient: () => ApiClient },
        ConnectionManager: { currentApiClient: () => ApiClient, getApiClient: () => ApiClient },
        // Old pages ask for modules by name; the controls are always there.
        require(names, done) {
            const list = [].concat(names).map((n) => modules[n]);
            if (typeof done === 'function') {
                Promise.resolve().then(() => done(...list));
            }
            return list[0];
        }
    });

    window.addEventListener('message', (event) => {
        if (event.source !== window.parent || event.origin !== location.origin || !event.data || event.data.lumara !== 'init') {
            return;
        }
        const first = !session;
        session = event.data.session;
        const style = document.documentElement.style;
        Object.keys(event.data.colors || {}).forEach((k) => {
            if (k.startsWith('--lm-')) {
                style.setProperty(k, event.data.colors[k]);
            }
        });
        document.documentElement.setAttribute('data-theme', event.data.theme === 'light' ? 'light' : 'dark');
        document.documentElement.setAttribute('data-form', event.data.form === 'touch' ? 'touch' : 'desktop');
        style.fontSize = event.data.fontSize || '';
        if (first) {
            load();
        }
    });

    if (framed) {
        tell('ready');
    } else {
        root.textContent = 'Plugin settings open from Lumara: Server, then Plugins.';
    }
}());
