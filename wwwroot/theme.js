(() => {
    const key = "labops-theme";
    const root = document.documentElement;
    const systemTheme = window.matchMedia("(prefers-color-scheme: dark)");
    const isTheme = (value) => value === "dark" || value === "light";

    const readCookie = () => document.cookie.match(/(?:^|;\s*)labops-theme=(dark|light)(?:;|$)/)?.[1];
    const writeCookie = (mode) => {
        const secure = location.protocol === "https:" ? "; Secure" : "";
        document.cookie = `${key}=${mode}; Path=/; Max-Age=31536000; SameSite=Lax${secure}`;
    };
    const readStorage = () => {
        try {
            return localStorage.getItem(key);
        } catch {
            return null;
        }
    };

    let selected = readCookie();
    const stored = readStorage();
    if (!selected && isTheme(stored)) {
        selected = stored;
        writeCookie(stored);
    }

    const apply = () => {
        const mode = selected ?? (systemTheme.matches ? "dark" : "light");
        root.dataset.bsTheme = mode;
        const theme = document.getElementById("radzen-theme-link");
        if (theme) {
            const href = theme.getAttribute("href");
            const stylesheet = mode === "dark" ? "/material-dark-base.css" : "/material-base.css";
            const next = href?.replace(/\/material(?:-dark)?-base\.css/, stylesheet);
            if (next && next !== href) theme.setAttribute("href", next);
        }
        document.getElementById("theme-toggle")?.setAttribute("aria-pressed", String(mode === "dark"));
    };

    apply();
    systemTheme.addEventListener("change", apply);
    window.addEventListener("pageshow", () => {
        selected = readCookie() ?? selected;
        apply();
    });
    document.addEventListener("DOMContentLoaded", () => {
        apply();
        window.Blazor?.addEventListener("enhancedload", apply);
    }, { once: true });

    document.addEventListener("click", (event) => {
        if (!(event.target instanceof Element) || !event.target.closest("#theme-toggle")) return;
        selected = root.dataset.bsTheme === "dark" ? "light" : "dark";
        writeCookie(selected);
        try {
            localStorage.setItem(key, selected);
        } catch {
            // The cookie still persists the preference when storage is unavailable.
        }
        apply();
    });
})();
