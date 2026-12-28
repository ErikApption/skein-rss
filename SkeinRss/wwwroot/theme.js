// Applies the saved color theme before the page paints, so there is no flash of the wrong theme.
(function () {
    var stored = null;
    try { stored = localStorage.getItem('skein-theme'); } catch (e) { /* storage blocked */ }
    var dark = stored ? stored === 'dark' : window.matchMedia('(prefers-color-scheme: dark)').matches;
    document.documentElement.classList.toggle('dark', dark);

    window.skein = {
        toggleTheme: function () {
            var isDark = document.documentElement.classList.toggle('dark');
            try { localStorage.setItem('skein-theme', isDark ? 'dark' : 'light'); } catch (e) { /* storage blocked */ }
        },
        timeZone: function () {
            return Intl.DateTimeFormat().resolvedOptions().timeZone;
        },
        // Slides the story tiles to a new order (FLIP): snapshotTiles records where each tile is,
        // and after the page has re-rendered playTiles moves each tile from its old place to its new one.
        // The page keeps its scroll position. The user stays where they are and sees the tiles move.
        snapshotTiles: function () {
            var scroller = document.querySelector('.content');
            tileSnapshot = { top: scroller ? scroller.scrollTop : 0, tiles: {} };
            document.querySelectorAll('.stories .tile[data-story]').forEach(function (el) {
                var r = el.getBoundingClientRect();
                tileSnapshot.tiles[el.dataset.story] = { x: r.left, y: r.top };
            });
        },
        playTiles: function () {
            var snap = tileSnapshot;
            tileSnapshot = null;
            if (!snap) { return; }
            var scroller = document.querySelector('.content');
            if (scroller) { scroller.scrollTop = snap.top; }
            if (window.matchMedia('(prefers-reduced-motion: reduce)').matches) { return; }
            // Only tiles on screen before or after the change slide; the rest just jump. All positions are read
            // first and the animations start after, so the browser lays out the page once, not once per tile.
            var vh = window.innerHeight;
            function onscreen(top, height) { return top < vh && top + height > 0; }
            var moves = [];
            document.querySelectorAll('.stories .tile[data-story]').forEach(function (el) {
                var old = snap.tiles[el.dataset.story];
                if (!old) { return; }
                var r = el.getBoundingClientRect();
                var dx = old.x - r.left;
                var dy = old.y - r.top;
                if (Math.abs(dx) < 1 && Math.abs(dy) < 1) { return; }
                if (!onscreen(r.top, r.height) && !onscreen(old.y, r.height)) { return; }
                moves.push({ el: el, dx: dx, dy: dy });
            });
            moves.forEach(function (m) {
                m.el.animate(
                    [{ transform: 'translate(' + m.dx + 'px,' + m.dy + 'px)' }, { transform: 'none' }],
                    { duration: 200, easing: 'cubic-bezier(.2,.8,.2,1)' });
            });
        }
    };
    var tileSnapshot = null;

    // Reports a story as seen once it has been on screen for 30 seconds (at least half of it visible, tab in front).
    // The page calls trackSeen after each render; tiles already watched are skipped, and each story is reported once.
    var SEEN_MS = 30000;
    var seen = { ref: null, observer: null, state: new Map(), reported: new Set() };
    function seenUpdate(el, visible) {
        var s = seen.state.get(el);
        if (!s) { s = { visible: false, timer: null }; seen.state.set(el, s); }
        if (visible !== null) { s.visible = visible; }
        var id = el.dataset.story;
        var should = s.visible && !document.hidden && !seen.reported.has(id);
        if (should && !s.timer) {
            s.timer = setTimeout(function () {
                s.timer = null;
                if (seen.reported.has(id) || !seen.ref) { return; }
                seen.reported.add(id);
                seen.ref.invokeMethodAsync("OnSeen", Number(id)).catch(function () { seen.reported.delete(id); });
            }, SEEN_MS);
        } else if (!should && s.timer) {
            clearTimeout(s.timer);
            s.timer = null;
        }
    }
    document.addEventListener("visibilitychange", function () {
        seen.state.forEach(function (_, el) { seenUpdate(el, null); });
    });
    window.skein.trackSeen = function (ref) {
        seen.ref = ref;
        if (!seen.observer) {
            seen.observer = new IntersectionObserver(function (entries) {
                entries.forEach(function (e) { seenUpdate(e.target, e.isIntersecting); });
            }, { threshold: 0.5 });
        }
        var current = new Set(document.querySelectorAll(".stories .tile[data-story]"));
        seen.state.forEach(function (s, el) {
            if (!current.has(el)) {
                if (s.timer) { clearTimeout(s.timer); }
                seen.observer.unobserve(el);
                seen.state.delete(el);
            }
        });
        current.forEach(function (el) {
            if (!seen.state.has(el)) {
                seen.state.set(el, { visible: false, timer: null });
                seen.observer.observe(el);
            }
        });
    };
    // Loads more stories as the end of the list comes near: the page shows a .load-more line while stories are
    // left, and calls watchEnd after every render. Watching again after each render also covers a list that is
    // still too short to fill the screen, because a new observer reports at once whether the line is in view.
    var endWatch = { observer: null, el: null };
    window.skein.watchEnd = function (ref) {
        var el = ref ? document.querySelector(".load-more") : null;
        if (el === endWatch.el) { return; }
        if (endWatch.observer) { endWatch.observer.disconnect(); endWatch.observer = null; }
        endWatch.el = el;
        if (!el) { return; }
        var scroller = document.querySelector(".content");
        var scrolls = scroller && /(auto|scroll)/.test(getComputedStyle(scroller).overflowY);
        endWatch.observer = new IntersectionObserver(function (entries) {
            if (!entries.some(function (e) { return e.isIntersecting; })) { return; }
            // One request per line: the next render brings a new line (or none) and a new observer.
            endWatch.observer.disconnect();
            endWatch.el = null;
            ref.invokeMethodAsync("OnNearEnd").catch(function () { /* the circuit is gone */ });
        }, { root: scrolls ? scroller : null, rootMargin: "0px 0px 800px 0px" });
        endWatch.observer.observe(el);
    };

    window.skein.stopTrackingSeen = function () {
        seen.state.forEach(function (s) { if (s.timer) { clearTimeout(s.timer); } });
        seen.state.clear();
        if (seen.observer) { seen.observer.disconnect(); seen.observer = null; }
        seen.ref = null;
    };
    // "Install app" button. Browsers that can install the site fire beforeinstallprompt; the button is
    // in App.razor, outside the Blazor root, and stays hidden until then.
    var installEvent = null;
    function installButton() { return document.getElementById('install-app'); }
    window.addEventListener('beforeinstallprompt', function (e) {
        e.preventDefault();
        installEvent = e;
        var b = installButton();
        if (b) { b.classList.add('available'); }
    });
    window.addEventListener('appinstalled', function () {
        installEvent = null;
        var b = installButton();
        if (b) { b.classList.remove('available'); }
    });
    document.addEventListener('DOMContentLoaded', function () {
        var b = installButton();
        if (!b) { return; }
        if (installEvent) { b.classList.add('available'); }
        b.addEventListener('click', function () {
            if (!installEvent) { return; }
            var e = installEvent;
            installEvent = null;
            b.classList.remove('available');
            e.prompt();
        });
    });
})();