/*
 * HappyFin - welcome screen for the Jellyfin web client (browser, Tizen, webOS, ...).
 *
 * Loaded by index.html (tag added by the plugin). Asks the server whether the logged-in user should
 * see the welcome message, draws it, and tells the server when the user closes it.
 *
 * Deliberately old-school JavaScript (var, no arrow functions, no CSS gap/inset/min()) so that it also
 * runs in the old Chromium builds of TV web apps. Text from the server is only ever inserted as text
 * (textContent), never as HTML. Colours come from the active theme (Nebula's --jt-* variables) and
 * fall back to Nebula's own colours when no such theme is active.
 */
(function () {
    'use strict';

    if (window.HappyFinWelcome) {
        return;
    }

    var ENDPOINT = 'HappyFin/Welcome';
    var NOTICE_ENDPOINT = 'HappyFin/Notice';   // "we are full" (stream limit) and server announcements
    var STYLE_ID = 'happyfin-welcome-style';
    var ROOT_CLASS = 'happyfin-welcome';

    var checkedFor = null;   // user id we already asked the server about
    var failures = 0;
    var noticeFailures = 0;
    var skipped = 0;           // rounds skipped while the server does not answer
    var waiting = null;        // a notice that arrived while another screen was open (the server hands it over only once)
    var overlay = null;

    // ---------------------------------------------------------------- styling

    var CSS = [
        '.happyfin-welcome{position:fixed;top:0;left:0;right:0;bottom:0;z-index:2147483000;display:flex;align-items:center;justify-content:center;',
        'padding:1em;box-sizing:border-box;background:rgba(0,0,0,.72);-webkit-backdrop-filter:blur(8px);backdrop-filter:blur(8px);',
        'font-family:var(--jt-font,"Inter Variable","Inter","Noto Sans","Segoe UI",Roboto,Helvetica,Arial,sans-serif);',
        'color:var(--jt-text,#f5f5f4);-webkit-animation:hfFade .25s ease-out;animation:hfFade .25s ease-out}',

        '.happyfin-welcome *{box-sizing:border-box}',

        '.happyfin-welcome .hf-card{position:relative;display:flex;flex-direction:column;width:34em;max-width:94vw;max-height:94vh;padding:2.2em 2.2em 1.8em;',
        'border-radius:var(--jt-radius-l,1em);border:1px solid var(--jt-accent-line,rgba(6,182,212,.28));',
        'background:radial-gradient(70% 60% at 0 0,rgba(var(--jt-accent-rgb,6,182,212),.2),rgba(var(--jt-accent-rgb,6,182,212),0)),',
        'linear-gradient(180deg,var(--jt-bg-3,#001a2e) 0,var(--jt-bg-2,#0a141a) 55%,var(--jt-bg-1,#050a0f) 100%);',
        'box-shadow:0 18px 50px rgba(0,0,0,.6),0 0 40px rgba(var(--jt-accent-rgb,6,182,212),.12);',
        '-webkit-animation:hfRise .3s ease-out;animation:hfRise .3s ease-out}',

        /* short accent line above the title, like the thin rule above the meta row on the home screen */
        '.happyfin-welcome .hf-rule{width:3.2em;height:2px;margin:0 0 1.1em;border-radius:2px;',
        'background:var(--jt-gradient,linear-gradient(135deg,#22d3ee,#06b6d4))}',

        '.happyfin-welcome .hf-title{margin:0 0 .55em;font-size:1.9em;line-height:1.15;font-weight:700;letter-spacing:-.01em;',
        'color:var(--jt-text,#f5f5f4);word-wrap:break-word}',

        /* the text scrolls, the button below it always stays visible */
        '.happyfin-welcome .hf-text{-webkit-box-flex:1;flex:1 1 auto;min-height:0;overflow-y:auto;margin:0 0 1.5em;padding-right:.3em;',
        'font-size:1.1em;line-height:1.55;color:var(--jt-text-2,rgba(245,245,244,.72));word-wrap:break-word;overflow-wrap:break-word}',
        '.happyfin-welcome .hf-btn{-webkit-box-flex:0;flex:none}',

        /* markup elements */
        '.happyfin-welcome .hf-text p{margin:0 0 .9em}',
        '.happyfin-welcome .hf-text>:last-child{margin-bottom:0}',
        '.happyfin-welcome .hf-text strong{font-weight:700;color:var(--jt-text,#f5f5f4)}',
        '.happyfin-welcome .hf-text em{font-style:italic}',
        '.happyfin-welcome .hf-text code{padding:.1em .4em;border-radius:.35em;font-family:ui-monospace,SFMono-Regular,Menlo,Consolas,monospace;',
        'font-size:.92em;background:var(--jt-surface-3,rgba(255,255,255,.11));color:var(--jt-text,#f5f5f4)}',
        '.happyfin-welcome .hf-text .hf-h{margin:1.1em 0 .45em;line-height:1.25;font-weight:700;color:var(--jt-accent-2,#22d3ee)}',
        '.happyfin-welcome .hf-text .hf-h:first-child{margin-top:0}',
        '.happyfin-welcome .hf-text .hf-h1{font-size:1.45em;color:var(--jt-text,#f5f5f4)}',
        '.happyfin-welcome .hf-text .hf-h2{font-size:1.2em}',
        '.happyfin-welcome .hf-text .hf-h3{font-size:.95em;letter-spacing:.08em;text-transform:uppercase;',
        'font-family:ui-monospace,SFMono-Regular,Menlo,Consolas,monospace}',
        '.happyfin-welcome .hf-text ul,.happyfin-welcome .hf-text ol{margin:0 0 .9em;padding-left:1.5em}',
        '.happyfin-welcome .hf-text li{margin:0 0 .35em;padding-left:.2em}',
        '.happyfin-welcome .hf-text li::marker{color:var(--jt-accent-2,#22d3ee);font-weight:700}',
        '.happyfin-welcome .hf-text blockquote{margin:0 0 .9em;padding:.7em 1em;border-left:3px solid var(--jt-accent,#06b6d4);',
        'border-radius:0 var(--jt-radius,.65em) var(--jt-radius,.65em) 0;background:var(--jt-accent-softer,rgba(6,182,212,.07));',
        'color:var(--jt-text,#f5f5f4)}',
        '.happyfin-welcome .hf-text hr{height:1px;margin:1.2em 0;border:0;background:var(--jt-accent-line,rgba(6,182,212,.28))}',

        /* warning tone (server announcements): amber instead of cyan */
        '.happyfin-welcome .hf-card.hf-warn{border-color:rgba(245,158,11,.4);',
        'background:radial-gradient(70% 60% at 0 0,rgba(245,158,11,.18),rgba(245,158,11,0)),',
        'linear-gradient(180deg,var(--jt-bg-3,#001a2e) 0,var(--jt-bg-2,#0a141a) 55%,var(--jt-bg-1,#050a0f) 100%);',
        'box-shadow:0 18px 50px rgba(0,0,0,.6),0 0 40px rgba(245,158,11,.12)}',
        '.happyfin-welcome .hf-warn .hf-rule{background:linear-gradient(135deg,#fbbf24,#f59e0b)}',
        '.happyfin-welcome .hf-warn .hf-text strong{color:#fbbf24}',

        /* "now watching" list (stream limit screen) */
        '.happyfin-welcome .hf-watch{margin:1.2em 0 0;padding:1em 1.1em;border-radius:var(--jt-radius,.65em);',
        'border:1px solid var(--jt-accent-line,rgba(6,182,212,.28));background:var(--jt-accent-softer,rgba(6,182,212,.07))}',
        '.happyfin-welcome .hf-watch-title{margin:0 0 .7em;font-size:.8em;font-weight:700;letter-spacing:.09em;text-transform:uppercase;',
        'font-family:ui-monospace,SFMono-Regular,Menlo,Consolas,monospace;color:var(--jt-accent-2,#22d3ee)}',
        '.happyfin-welcome .hf-watcher{display:-webkit-box;display:flex;-webkit-box-align:center;align-items:center;margin:0 0 .6em}',
        '.happyfin-welcome .hf-watcher:last-child{margin-bottom:0}',
        '.happyfin-welcome .hf-avatar{-webkit-box-flex:0;flex:none;width:2.3em;height:2.3em;margin-right:.8em;border-radius:50%;',
        'display:-webkit-box;display:flex;-webkit-box-align:center;align-items:center;-webkit-box-pack:center;justify-content:center;',
        'font-weight:700;color:#04121a;text-transform:uppercase;background:var(--jt-gradient,linear-gradient(135deg,#22d3ee,#06b6d4))}',
        '.happyfin-welcome .hf-who{min-width:0}',
        '.happyfin-welcome .hf-who strong{display:block;color:var(--jt-text,#f5f5f4);word-wrap:break-word}',
        '.happyfin-welcome .hf-who span{display:block;font-size:.9em;opacity:.8;word-wrap:break-word}',

        /* big, full-width pill: easy to hit with a finger, a mouse or a remote */
        '.happyfin-welcome .hf-btn{display:block;width:100%;min-height:3.4em;margin:0;padding:.9em 1.4em;border:0;border-radius:999px;',
        'font:inherit;font-size:1.15em;font-weight:600;letter-spacing:.01em;text-align:center;cursor:pointer;',
        'background:#fff;color:#0a0a0a;-webkit-appearance:none;appearance:none;',
        'transition:transform .15s ease,box-shadow .15s ease;-webkit-tap-highlight-color:transparent}',
        '.happyfin-welcome .hf-btn:hover{transform:scale(1.02)}',
        '.happyfin-welcome .hf-btn:focus,.happyfin-welcome .hf-btn:active{outline:0;transform:scale(1.03);',
        'box-shadow:var(--jt-tv-glow,0 0 0 3px #06b6d4,0 0 22px rgba(6,182,212,.55))}',

        /* TV layouts and big touch screens get everything a bit larger */
        'html.layout-tv .happyfin-welcome .hf-card,body.layout-tv .happyfin-welcome .hf-card{font-size:1.35em}',
        '@media (max-width:480px){.happyfin-welcome .hf-card{padding:1.6em 1.4em 1.3em}.happyfin-welcome .hf-title{font-size:1.6em}}',

        '@-webkit-keyframes hfFade{from{opacity:0}to{opacity:1}}@keyframes hfFade{from{opacity:0}to{opacity:1}}',
        '@-webkit-keyframes hfRise{from{opacity:0;-webkit-transform:translateY(12px)}to{opacity:1;-webkit-transform:none}}',
        '@keyframes hfRise{from{opacity:0;transform:translateY(12px)}to{opacity:1;transform:none}}',
        '@media (prefers-reduced-motion:reduce){.happyfin-welcome,.happyfin-welcome .hf-card{-webkit-animation:none;animation:none}}'
    ].join('');

    function ensureStyle() {
        if (document.getElementById(STYLE_ID)) {
            return;
        }
        var style = document.createElement('style');
        style.id = STYLE_ID;
        style.appendChild(document.createTextNode(CSS));
        (document.head || document.documentElement).appendChild(style);
    }

    // ---------------------------------------------------------------- markup (safe: DOM nodes only, never HTML)
    //
    // Supported (a small Markdown): "# / ## / ###" headings, **bold**, *italic*, `code`, "- " bullets, "1. " numbered
    // lists, "> " quote, "---" divider, and colours as [red]text[/red] (names below, or [#ff8800]). Anything else is shown
    // exactly as typed. There are deliberately no links or images: nothing can be clicked on a TV remote.

    var COLORS = {
        accent: 'var(--jt-accent-2,#22d3ee)', cyan: '#22d3ee', green: '#4ade80', yellow: '#facc15', orange: '#fb923c',
        red: '#f87171', pink: '#f472b6', purple: '#c084fc', blue: '#60a5fa', grey: '#9ca3af', gray: '#9ca3af', white: '#ffffff'
    };

    function colorOf(name) {
        var n = name.toLowerCase();
        if (COLORS.hasOwnProperty(n)) {
            return COLORS[n];
        }
        return /^#([0-9a-f]{3}|[0-9a-f]{6})$/i.test(name) ? name : null;   // validated, so safe for style.color
    }

    function el(tag, className) {
        var e = document.createElement(tag);
        if (className) {
            e.className = className;
        }
        return e;
    }

    var INLINE = [
        { re: /\*\*([\s\S]+?)\*\*/, tag: 'strong' },
        { re: /`([^`\n]+)`/, tag: 'code', plain: true },
        { re: /\[(#?[A-Za-z0-9]+)\]([\s\S]+?)\[\/\1\]/, tag: 'color' },
        { re: /\*([^*\s](?:[^*\n]*[^*\s])?)\*/, tag: 'em' }
    ];

    function inline(parent, text) {
        while (text) {
            var best = null;
            for (var i = 0; i < INLINE.length; i++) {
                var m = INLINE[i].re.exec(text);
                if (m && (best === null || m.index < best.m.index)) {
                    best = { rule: INLINE[i], m: m };
                }
            }
            if (!best) {
                parent.appendChild(document.createTextNode(text));
                return;
            }
            var match = best.m;
            if (match.index > 0) {
                parent.appendChild(document.createTextNode(text.slice(0, match.index)));
            }
            var rest = text.slice(match.index + match[0].length);
            var node;
            if (best.rule.tag === 'color') {
                var color = colorOf(match[1]);
                if (color === null) {
                    // unknown colour name: show it as typed, but still format what is inside
                    parent.appendChild(document.createTextNode('[' + match[1] + ']'));
                    inline(parent, match[2] + '[/' + match[1] + ']');
                    text = rest;
                    continue;
                }
                node = el('span');
                node.style.color = color;
                inline(node, match[2]);
            } else if (best.rule.plain) {
                node = el(best.rule.tag);
                node.appendChild(document.createTextNode(match[1]));
            } else {
                node = el(best.rule.tag);
                inline(node, match[1]);
            }
            parent.appendChild(node);
            text = rest;
        }
    }

    function lines(parent, list) {   // lines of one block, separated by line breaks
        for (var i = 0; i < list.length; i++) {
            if (i > 0) {
                parent.appendChild(el('br'));
            }
            inline(parent, list[i]);
        }
    }

    var RE_HR = /^\s*(-{3,}|\*{3,}|_{3,})\s*$/;
    var RE_HEADING = /^(#{1,3})\s+(.*)$/;
    var RE_QUOTE = /^>\s?(.*)$/;
    var RE_BULLET = /^\s*[-*\u2022]\s+(.*)$/;
    var RE_NUMBER = /^\s*(\d+)[.)]\s+(.*)$/;

    function isSpecial(line) {
        return RE_HR.test(line) || RE_HEADING.test(line) || RE_QUOTE.test(line) || RE_BULLET.test(line) || RE_NUMBER.test(line);
    }

    /** Fills <container> with the formatted version of <text>. Never uses innerHTML. */
    function render(text, container) {
        while (container.firstChild) {
            container.removeChild(container.firstChild);
        }
        var all = String(text || '').replace(/\r\n?/g, '\n').split('\n');
        var i = 0;
        while (i < all.length) {
            var line = all[i].replace(/\s+$/, '');
            var m;
            if (!line.trim()) {
                i++;
            } else if (RE_HR.test(line)) {
                container.appendChild(el('hr'));
                i++;
            } else if ((m = RE_HEADING.exec(line))) {
                var h = el('div', 'hf-h hf-h' + m[1].length);
                h.setAttribute('role', 'heading');
                inline(h, m[2]);
                container.appendChild(h);
                i++;
            } else if (RE_QUOTE.test(line)) {
                var quoted = [];
                while (i < all.length && (m = RE_QUOTE.exec(all[i].replace(/\s+$/, '')))) {
                    quoted.push(m[1]);
                    i++;
                }
                var q = el('blockquote');
                lines(q, quoted);
                container.appendChild(q);
            } else if (RE_BULLET.test(line)) {
                var ul = el('ul');
                while (i < all.length && (m = RE_BULLET.exec(all[i].replace(/\s+$/, '')))) {
                    var bi = el('li');
                    inline(bi, m[1]);
                    ul.appendChild(bi);
                    i++;
                }
                container.appendChild(ul);
            } else if (RE_NUMBER.test(line)) {
                var ol = el('ol');
                var first = RE_NUMBER.exec(line)[1];
                if (first !== '1') {
                    ol.setAttribute('start', String(parseInt(first, 10)));
                }
                while (i < all.length && (m = RE_NUMBER.exec(all[i].replace(/\s+$/, '')))) {
                    var ni = el('li');
                    inline(ni, m[2]);
                    ol.appendChild(ni);
                    i++;
                }
                container.appendChild(ol);
            } else {
                var para = [];
                while (i < all.length && all[i].trim() && !(para.length && isSpecial(all[i].replace(/\s+$/, '')))) {
                    para.push(all[i].replace(/\s+$/, ''));
                    i++;
                }
                var p = el('p');
                lines(p, para);
                container.appendChild(p);
            }
        }
    }

    // ---------------------------------------------------------------- overlay

    // Back/Escape keys of desktop browsers and of the TV platforms (webOS 461, Tizen 10009).
    function isBackKey(e) {
        var k = e.key;
        return e.keyCode === 27 || e.keyCode === 461 || e.keyCode === 10009 || e.keyCode === 8 ||
            k === 'Escape' || k === 'GoBack' || k === 'BrowserBack' || k === 'XF86Back';
    }

    function show(content, persist) {
        if (overlay) {
            if (!persist) {
                waiting = content;
            }
            return;
        }
        ensureStyle();

        var previousFocus = document.activeElement;
        var appRoot = document.getElementById('reactRoot');

        var root = document.createElement('div');
        root.className = ROOT_CLASS;
        root.setAttribute('role', 'dialog');
        root.setAttribute('aria-modal', 'true');
        root.setAttribute('aria-labelledby', 'hf-welcome-title');
        root.setAttribute('aria-describedby', 'hf-welcome-text');

        var card = document.createElement('div');
        card.className = 'hf-card' + (content.tone === 'warn' ? ' hf-warn' : '');

        var rule = document.createElement('div');
        rule.className = 'hf-rule';

        var title = document.createElement('h2');
        title.className = 'hf-title';
        title.id = 'hf-welcome-title';
        title.textContent = content.title || '';

        var text = document.createElement('div');
        text.className = 'hf-text';
        text.id = 'hf-welcome-text';
        render(content.text || '', text);

        var button = document.createElement('button');
        button.type = 'button';
        button.className = 'hf-btn';
        button.textContent = content.button || 'OK';

        // Who is watching (stream limit screen). Built with textContent only: names and titles are user data.
        if (content.watchers && content.watchers.length) {
            var box = document.createElement('div');
            box.className = 'hf-watch';
            var heading = document.createElement('div');
            heading.className = 'hf-watch-title';
            heading.textContent = content.watchersTitle || '';
            box.appendChild(heading);
            for (var i = 0; i < content.watchers.length && i < 20; i++) {
                var w = content.watchers[i];
                var row = document.createElement('div');
                row.className = 'hf-watcher';
                var avatar = document.createElement('div');
                avatar.className = 'hf-avatar';
                avatar.textContent = String(w.name || '?').charAt(0);
                var who = document.createElement('div');
                who.className = 'hf-who';
                var name = document.createElement('strong');
                name.textContent = String(w.name || '');
                var what = document.createElement('span');
                what.textContent = [w.title, w.device].filter(function (x) { return !!x; }).join(' \u00b7 ');
                who.appendChild(name);
                if (what.textContent) {
                    who.appendChild(what);
                }
                row.appendChild(avatar);
                row.appendChild(who);
                box.appendChild(row);
            }
            text.appendChild(box);
        }

        card.appendChild(rule);
        if (title.textContent) {
            card.appendChild(title);
        }
        card.appendChild(text);
        card.appendChild(button);
        root.appendChild(card);

        function close() {
            if (!overlay) {
                return;
            }
            document.removeEventListener('keydown', onKey, true);
            if (root.parentNode) {
                root.parentNode.removeChild(root);
            }
            overlay = null;
            if (appRoot && appRoot.removeAttribute) {
                appRoot.removeAttribute('inert');
            }
            if (persist) {
                dismiss();
            }
            try {
                if (previousFocus && previousFocus.focus) {
                    previousFocus.focus();
                }
            } catch (ignore) { /* element is gone */ }
            if (waiting) {
                var next = waiting;
                waiting = null;
                show(next, false);
            }
        }

        // The overlay owns the keyboard / remote while it is open: nothing may leak to the app behind it.
        function onKey(e) {
            if (isBackKey(e)) {
                e.preventDefault();
                e.stopPropagation();
                if (e.type === 'keydown') {
                    close();
                }
                return;
            }
            if (e.keyCode === 13 || e.key === 'Enter' || e.keyCode === 32 || e.key === ' ') {
                e.preventDefault();
                e.stopPropagation();
                close();
                return;
            }
            // Arrows / Tab: the single button keeps the focus; up/down (and PageUp/PageDown) scroll long text.
            if ((e.keyCode >= 33 && e.keyCode <= 40) || e.keyCode === 9) {
                e.preventDefault();
                e.stopPropagation();
                var step = Math.max(40, Math.round(text.clientHeight * 0.8));
                if (e.keyCode === 40 || e.keyCode === 34) {
                    text.scrollTop += step;
                } else if (e.keyCode === 38 || e.keyCode === 33) {
                    text.scrollTop -= step;
                }
                button.focus();
            }
        }

        button.addEventListener('click', function (e) {
            e.preventDefault();
            close();
        });
        document.addEventListener('keydown', onKey, true);

        document.body.appendChild(root);
        if (appRoot && appRoot.setAttribute) {
            appRoot.setAttribute('inert', '');
        }
        overlay = root;

        // Focus after the paint so TV browsers really move the focus ring onto the button.
        button.focus();
        setTimeout(function () { if (overlay === root) { button.focus(); } }, 50);
    }

    // ---------------------------------------------------------------- server calls

    function client() {
        var c = window.ApiClient;
        if (!c || typeof c.accessToken !== 'function' || !c.accessToken()) {
            return null;
        }
        if (typeof c.getCurrentUserId !== 'function' || !c.getCurrentUserId()) {
            return null;
        }
        return c;
    }

    function language() {
        return document.documentElement.getAttribute('lang') || navigator.language || 'en';
    }

    function dismiss() {
        var c = client();
        if (!c) {
            return;
        }
        try {
            c.ajax({ type: 'POST', url: c.getUrl(ENDPOINT + '/Dismiss') });
        } catch (ignore) { /* shown again next time; harmless */ }
    }

    function isPlayingVideo() {
        return /\/video/i.test(window.location.hash || '') || !!document.querySelector('.videoPlayerContainer:not(.hide)');
    }

    function check() {
        if (overlay) {
            return;
        }
        var c = client();
        if (!c) {
            checkedFor = null;   // logged out: ask again after the next login (maybe another user)
            failures = 0;
            return;
        }
        var userId = c.getCurrentUserId();
        if (userId === checkedFor || isPlayingVideo() || backingOff(failures)) {
            return;
        }
        checkedFor = userId;

        var request;
        try {
            request = c.ajax({ type: 'GET', url: c.getUrl(ENDPOINT, { lang: language() }), dataType: 'json' });
        } catch (e) {
            checkedFor = null;
            failures++;
            return;
        }

        request.then(function (data) {
            failures = 0;
            if (data && data.show) {
                if (overlay) {
                    checkedFor = null;   // another screen is open: ask again after it is closed
                } else {
                    show({ title: data.title, text: data.text, button: data.button }, true);
                }
            }
        }, function () {
            checkedFor = null;
            failures++;
        });
    }

    // After 5 failures in a row (server restarting, connection gone) ask much less often, but never stop: an open tab
    // must pick up messages again once the server is back.
    function backingOff(count) {
        return count >= 5 && (++skipped % 20) !== 0;
    }

    // Asked every few seconds. Two jobs: (1) tells the server "this device can show the styled screen", so it does not send
    // a plain pop-up as well; (2) picks up the "we are full" notice when this viewer was just turned away by the stream limit.
    function checkNotice() {
        if (overlay) {
            return;   // the notice is only fetched when it can be shown (it is handed over once)
        }
        var c = client();
        if (!c || backingOff(noticeFailures)) {
            return;
        }
        var request;
        try {
            request = c.ajax({ type: 'GET', url: c.getUrl(NOTICE_ENDPOINT, { lang: language() }), dataType: 'json' });
        } catch (e) {
            noticeFailures++;
            return;
        }
        request.then(function (data) {
            noticeFailures = 0;
            if (data && data.show) {
                show({ title: data.title, text: data.text, button: data.button, watchers: data.watchers, watchersTitle: data.watchersTitle, tone: data.tone }, false);
            }
        }, function () {
            noticeFailures++;
        });
    }

    // ---------------------------------------------------------------- savings goal (progress bar in the top bar)

    var DONATE_ENDPOINT = 'HappyFin/Donate';
    var donate = null;        // last answer of the server
    var donatePill = null;
    var donateUser = null;
    var donateAge = 0;

    var DONATE_CSS = [
        '.hf-goal{display:-webkit-inline-box;display:inline-flex;-webkit-box-align:center;align-items:center;flex:none;margin:0 .5em;',
        'padding:.35em .8em;border-radius:999px;border:1px solid var(--jt-accent-line,rgba(6,182,212,.35));cursor:pointer;',
        'background:var(--jt-accent-softer,rgba(6,182,212,.08));color:var(--jt-text,#f5f5f4);font:inherit;font-size:.82em;white-space:nowrap}',
        '.hf-goal:hover,.hf-goal:focus{outline:0;box-shadow:0 0 0 2px var(--jt-accent,#06b6d4)}',
        '.hf-diamond{position:absolute;right:-.1em;bottom:-.1em;font-size:.6em;line-height:1;pointer-events:none}',
        '.hf-bar{display:inline-block;position:relative;overflow:hidden;width:7em;height:.6em;margin:0 .7em;border-radius:999px;',
        'background:rgba(255,255,255,.16)}',
        '.hf-fill{position:absolute;top:0;left:0;bottom:0;width:0;border-radius:999px;',
        'background-color:var(--jt-accent,#06b6d4);',
        'background-image:linear-gradient(45deg,rgba(255,255,255,.35) 25%,transparent 25%,transparent 50%,rgba(255,255,255,.35) 50%,',
        'rgba(255,255,255,.35) 75%,transparent 75%,transparent);background-size:1em 1em;',
        'transition:width 1.6s cubic-bezier(.2,.8,.2,1);-webkit-animation:hfStripes .9s linear infinite;animation:hfStripes .9s linear infinite}',
        '.happyfin-welcome .hf-bar{display:block;width:100%;height:1.1em;margin:0 0 .6em;flex:none}',
        '.happyfin-welcome .hf-amount{margin:0 0 1em;font-size:1.25em;font-weight:700;color:var(--jt-text,#f5f5f4)}',
        '@media (max-width:700px){.hf-goal{margin:0 .2em;padding:.35em .55em}.hf-goal .hf-bar{width:3em;margin:0 .4em 0 0}.hf-goal .hf-goal-text{display:none}}',
        '@-webkit-keyframes hfStripes{from{background-position:0 0}to{background-position:1em 0}}',
        '@keyframes hfStripes{from{background-position:0 0}to{background-position:1em 0}}',
        '@media (prefers-reduced-motion:reduce){.hf-fill{-webkit-animation:none;animation:none;transition:none}}'
    ].join('');

    function bar(percent) {
        var outer = el('span', 'hf-bar');
        var fill = el('span', 'hf-fill');
        outer.appendChild(fill);
        setTimeout(function () { fill.style.width = percent + '%'; }, 60);   // from empty to the current level
        return outer;
    }

    function ensureGoalStyle() {
        ensureStyle();
        if (!document.getElementById(STYLE_ID + '-goal')) {
            var style = el('style');
            style.id = STYLE_ID + '-goal';
            style.appendChild(document.createTextNode(DONATE_CSS));
            document.head.appendChild(style);
        }
    }

    // A diamond on the own user button (top right) for people who gave something.
    // LET OP: aanpassen aan 12.4 (the user button: new layout and TV/classic layout).
    function placeDiamond() {
        var buttons = document.querySelectorAll('.MuiAppBar-root button[aria-controls="app-user-menu"], .skinHeader .headerUserButton');
        for (var i = 0; i < buttons.length; i++) {
            var badge = buttons[i].querySelector('.hf-diamond');
            if (donate && donate.donor) {
                if (!badge) {
                    ensureGoalStyle();
                    badge = el('span', 'hf-diamond');
                    badge.textContent = '\uD83D\uDC8E';
                    badge.setAttribute('aria-hidden', 'true');
                    buttons[i].style.position = 'relative';
                    buttons[i].appendChild(badge);
                }
            } else if (badge) {
                badge.parentNode.removeChild(badge);
            }
        }
    }

    function removePill() {
        if (donatePill && donatePill.parentNode) {
            donatePill.parentNode.removeChild(donatePill);
        }
        donatePill = null;
    }

    // LET OP: aanpassen aan 12.4 (where the top bar is: the new layout uses a MUI app bar, TV and classic use .skinHeader).
    function headerSlot() {
        var bars = document.querySelectorAll('.MuiAppBar-root .MuiToolbar-root, .skinHeader .headerRight');
        for (var i = 0; i < bars.length; i++) {
            if (bars[i].offsetWidth) {
                return bars[i];
            }
        }
        return null;
    }

    function placePill() {
        if (!donate || !donate.show || isPlayingVideo()) {
            removePill();
            return;
        }
        var slot = headerSlot();
        if (!slot || (donatePill && donatePill.parentNode === slot)) {
            return;
        }
        removePill();
        ensureGoalStyle();
        var pill = el('button', 'hf-goal');
        pill.type = 'button';
        pill.title = donate.title + ': ' + donate.progress;
        pill.setAttribute('aria-label', pill.title);
        pill.appendChild(bar(donate.percent));
        var label = el('span', 'hf-goal-text');
        label.textContent = donate.progress;
        pill.appendChild(label);
        var percent = el('span');
        percent.textContent = '\u00a0' + donate.percent + '%';
        pill.appendChild(percent);
        pill.addEventListener('click', openGoal);
        slot.insertBefore(pill, slot.classList.contains('headerRight') ? slot.firstChild : slot.lastElementChild);
        donatePill = pill;
    }

    function openGoal() {
        if (overlay || !donate || !donate.show) {
            return;
        }
        var data = donate;
        var previousFocus = document.activeElement;
        var appRoot = document.getElementById('reactRoot');
        var root = el('div', ROOT_CLASS);
        root.setAttribute('role', 'dialog');
        root.setAttribute('aria-modal', 'true');
        var card = el('div', 'hf-card');
        card.appendChild(el('div', 'hf-rule'));
        var title = el('h2', 'hf-title');
        title.textContent = data.title;
        card.appendChild(title);
        var body = el('div', 'hf-text');
        body.appendChild(bar(data.percent));
        var amount = el('div', 'hf-amount');
        amount.textContent = data.progress + ' (' + data.percent + '%)';
        body.appendChild(amount);
        if (data.mine) {
            var mine = el('p');
            var strong = el('strong');
            strong.textContent = data.mine;
            mine.appendChild(strong);
            body.appendChild(mine);
        }
        var message = el('div');
        render(data.text, message);
        body.appendChild(message);
        if (data.supporters && data.supporters.length) {
            var thanks = el('p');
            thanks.textContent = data.supportersTitle + ': ' + data.supporters.join(', ');
            body.appendChild(thanks);
        }
        card.appendChild(body);
        var close = el('button', 'hf-btn');
        close.type = 'button';
        close.textContent = data.close;
        card.appendChild(close);
        root.appendChild(card);

        function done() {
            document.removeEventListener('keydown', onKey, true);
            if (root.parentNode) {
                root.parentNode.removeChild(root);
            }
            overlay = null;
            if (appRoot) {
                appRoot.removeAttribute('inert');
            }
            if (previousFocus && previousFocus.focus) {
                previousFocus.focus();
            }
            if (waiting) {
                var next = waiting;
                waiting = null;
                show(next, false);
            }
        }

        function onKey(e) {
            if (isBackKey(e)) {
                e.preventDefault();
                e.stopPropagation();
                done();
                return;
            }
            // Arrows and Tab move between the links and the close button, and never reach the app behind.
            if ((e.keyCode >= 37 && e.keyCode <= 40) || e.keyCode === 9) {
                e.preventDefault();
                e.stopPropagation();
                var items = root.querySelectorAll('button');
                var at = Array.prototype.indexOf.call(items, document.activeElement);
                var back = e.keyCode === 37 || e.keyCode === 38 || (e.keyCode === 9 && e.shiftKey);
                items[(at + (back ? items.length - 1 : 1)) % items.length].focus();
            }
        }

        close.addEventListener('click', done);
        document.addEventListener('keydown', onKey, true);
        document.body.appendChild(root);
        if (appRoot) {
            appRoot.setAttribute('inert', '');
        }
        overlay = root;
        close.focus();
    }

    function remember(userId, data) {
        try {
            window.localStorage.setItem('happyfin-goal-' + userId, JSON.stringify(data));
        } catch (ignore) { /* private window or full: only the head start is lost */ }
    }

    function remembered(userId) {
        try {
            return JSON.parse(window.localStorage.getItem('happyfin-goal-' + userId));
        } catch (ignore) {
            return null;
        }
    }

    function checkGoal() {
        var c = client();
        if (!c) {
            donate = null;
            donateUser = null;
            removePill();
            placeDiamond();
            return;
        }
        donateAge++;
        if (c.getCurrentUserId() !== donateUser || donateAge >= 30) {   // once a minute
            if (c.getCurrentUserId() !== donateUser) {
                donate = null;   // never show the previous user's gift
                removePill();
            }
            donateUser = c.getCurrentUserId();
            donateAge = 0;
            if (!donate) {
                donate = remembered(donateUser);   // draw at once with the last known state, then refresh
                placePill();
                placeDiamond();
            }
            try {
                c.ajax({ type: 'GET', url: c.getUrl(DONATE_ENDPOINT, { lang: language() }), dataType: 'json' }).then(function (data) {
                    var changed = JSON.stringify(data) !== JSON.stringify(donate);
                    donate = data;
                    remember(donateUser, data);
                    if (changed) {
                        removePill();
                    }
                    placePill();
                    placeDiamond();
                }, function () { });
            } catch (ignore) { /* next round */ }
        }
        placePill();   // the app redraws its top bar now and then
        placeDiamond();
    }

    // ---------------------------------------------------------------- public API (used by the settings page preview)

    window.HappyFinWelcome = {
        /** Renders markup into a container (used by tests). */
        render: render,
        /** Shows the screen without saving anything. Replaces {name} with the current user's name. */
        preview: function (content) {
            var c = window.ApiClient;
            var done = function (name) {
                var fill = function (s) { return String(s || '').split('{name}').join(name || ''); };
                show({ title: fill(content.title), text: fill(content.text), button: content.button,
                    watchers: content.watchers, watchersTitle: content.watchersTitle, tone: content.tone }, false);
            };
            try {
                Promise.resolve(c && c.getCurrentUser ? c.getCurrentUser() : null).then(function (u) {
                    done(u && u.Name);
                }, function () { done(''); });
            } catch (e) {
                done('');
            }
        }
    };

    // The app is often not logged in yet, or has no top bar yet, when this script starts. Look often (cheap, no server
    // calls) and ask the server the moment a user is there.
    var seenUser = null;
    function quick() {
        var c = client();
        var userId = c ? c.getCurrentUserId() : null;
        if (userId !== seenUser) {
            seenUser = userId;
            if (userId) {
                check();
                checkGoal();
            }
        } else if (userId) {
            placePill();
            placeDiamond();
        }
    }

    setInterval(quick, 200);
    setInterval(check, 2000);
    setInterval(checkNotice, 3000);
    setTimeout(quick, 0);
    setInterval(checkGoal, 2000);
})();
