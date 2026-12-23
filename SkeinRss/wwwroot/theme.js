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
})();
