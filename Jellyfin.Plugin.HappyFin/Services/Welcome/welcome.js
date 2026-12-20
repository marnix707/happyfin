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
    var STYLE_ID = 'happyfin-welcome-style';
    var ROOT_CLASS = 'happyfin-welcome';

    var checkedFor = null;   // user id we already asked the server about
    var failures = 0;
    var overlay = null;

    // ---------------------------------------------------------------- styling

    var CSS = [
        '.happyfin-welcome{position:fixed;top:0;left:0;right:0;bottom:0;z-index:2147483000;display:flex;align-items:center;justify-content:center;',
        'padding:1em;box-sizing:border-box;background:rgba(0,0,0,.72);-webkit-backdrop-filter:blur(8px);backdrop-filter:blur(8px);',
        'font-family:var(--jt-font,"Inter Variable","Inter","Noto Sans","Segoe UI",Roboto,Helvetica,Arial,sans-serif);',
        'color:var(--jt-text,#f5f5f4);-webkit-animation:hfFade .25s ease-out;animation:hfFade .25s ease-out}',

        '.happyfin-welcome *{box-sizing:border-box}',

        '.happyfin-welcome .hf-card{position:relative;width:34em;max-width:94vw;max-height:94vh;overflow:auto;padding:2.2em 2.2em 1.8em;',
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

        '.happyfin-welcome .hf-text{margin:0 0 1.7em;font-size:1.1em;line-height:1.55;white-space:pre-line;',
        'color:var(--jt-text-2,rgba(245,245,244,.72));word-wrap:break-word}',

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

    // ---------------------------------------------------------------- overlay

    // Back/Escape keys of desktop browsers and of the TV platforms (webOS 461, Tizen 10009).
    function isBackKey(e) {
        var k = e.key;
        return e.keyCode === 27 || e.keyCode === 461 || e.keyCode === 10009 || e.keyCode === 8 ||
            k === 'Escape' || k === 'GoBack' || k === 'BrowserBack' || k === 'XF86Back';
    }

    function show(content, persist) {
        if (overlay) {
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
        card.className = 'hf-card';

        var rule = document.createElement('div');
        rule.className = 'hf-rule';

        var title = document.createElement('h2');
        title.className = 'hf-title';
        title.id = 'hf-welcome-title';
        title.textContent = content.title || '';

        var text = document.createElement('p');
        text.className = 'hf-text';
        text.id = 'hf-welcome-text';
        text.textContent = content.text || '';

        var button = document.createElement('button');
        button.type = 'button';
        button.className = 'hf-btn';
        button.textContent = content.button || 'OK';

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
            // Arrows / Tab: the single button keeps the focus.
            if ((e.keyCode >= 37 && e.keyCode <= 40) || e.keyCode === 9) {
                e.preventDefault();
                e.stopPropagation();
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
        if (userId === checkedFor || failures >= 5 || isPlayingVideo()) {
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
                show({ title: data.title, text: data.text, button: data.button }, true);
            }
        }, function () {
            checkedFor = null;
            failures++;
        });
    }

    // ---------------------------------------------------------------- public API (used by the settings page preview)

    window.HappyFinWelcome = {
        /** Shows the screen without saving anything. Replaces {name} with the current user's name. */
        preview: function (content) {
            var c = window.ApiClient;
            var done = function (name) {
                var fill = function (s) { return String(s || '').split('{name}').join(name || ''); };
                show({ title: fill(content.title), text: fill(content.text), button: content.button }, false);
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

    setInterval(check, 2000);
    setTimeout(check, 500);
})();
