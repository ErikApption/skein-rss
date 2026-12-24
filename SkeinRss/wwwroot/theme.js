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
        }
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