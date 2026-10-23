/* XKWorkstation als installierbare App: Service-Worker-Registrierung, Installieren-Button/-Banner
 * (beforeinstallprompt bzw. iOS-Hinweis "Zum Home-Bildschirm") und Hinweis "Neue Version verfügbar".
 *
 * Zustände landen als Klassen auf <html> (außerhalb von Blazors DOM), damit Blazor-Re-Renders sie nicht zurücksetzen:
 *   pwa-standalone   als App gestartet
 *   pwa-can-install  Chromium hat die Installation angeboten -> [data-pwa-install]-Buttons sichtbar
 *   pwa-ios          iOS/iPadOS im Browser -> [data-pwa-ios]-Hinweise sichtbar
 *   pwa-banner-open  ein Banner ist offen; die Seite bekommt unten Platz, damit nichts verdeckt bleibt
 */
(() => {
    const root = document.documentElement;
    const DISMISS_KEY = "xk-pwa-install-dismissed";
    const DISMISS_DAYS = 30;
    const state = { installEvent: null, registration: null, updateRequested: false };

    const isStandalone = () => matchMedia("(display-mode: standalone)").matches || navigator.standalone === true;
    const isIos = () => /iphone|ipad|ipod/i.test(navigator.userAgent) || (navigator.platform === "MacIntel" && navigator.maxTouchPoints > 1);
    const store = {
        get: key => { try { return localStorage.getItem(key); } catch { return null; } },
        set: (key, value) => { try { localStorage.setItem(key, value); } catch { } },
    };
    const installDismissed = () => Date.now() - Number(store.get(DISMISS_KEY) || 0) < DISMISS_DAYS * 864e5;

    function flags() {
        const standalone = isStandalone();
        root.classList.toggle("pwa-standalone", standalone);
        root.classList.toggle("pwa-can-install", !!state.installEvent && !standalone);
        root.classList.toggle("pwa-ios", isIos() && !standalone);
    }

    // ── Banner (unten, eins zur Zeit; das Update hat Vorrang) ─────────
    function banner(kind, html) {
        const current = document.querySelector(".pwa-banner");
        if (current && (current.dataset.kind === kind || current.dataset.kind === "update")) return;
        current?.remove();
        const bar = document.createElement("div");
        bar.className = "pwa-banner";
        bar.dataset.kind = kind;
        bar.setAttribute("role", "status");
        bar.innerHTML = html;
        document.body.appendChild(bar);
        root.classList.add("pwa-banner-open");
        const measure = () => root.style.setProperty("--pwa-banner-h", bar.offsetHeight + "px");
        measure();
        new ResizeObserver(measure).observe(bar);
    }

    function closeBanner(bar) {
        if (!bar) return;
        if (bar.dataset.kind !== "update") store.set(DISMISS_KEY, String(Date.now()));
        bar.remove();
        root.classList.remove("pwa-banner-open");
    }

    const icon = '<img class="pwa-banner-icon" src="/icons/icon-192.png" alt="" />';
    const later = '<button type="button" class="btn-x ghost icon-only" data-pwa-dismiss aria-label="Später" title="Später"><i class="bi bi-x-lg"></i></button>';

    function offerInstall() {
        if (isStandalone() || installDismissed()) return;
        if (state.installEvent) {
            banner("install", `${icon}<span><strong>XKWorkstation als App</strong> – eigenes Fenster, Start vom Home-Bildschirm.</span>
                <button type="button" class="btn-x primary" data-pwa-install><i class="bi bi-download"></i> Installieren</button>${later}`);
        } else if (isIos()) {
            banner("ios", `${icon}<span><strong>Als App nutzen:</strong> In Safari auf <i class="bi bi-box-arrow-up" aria-label="Teilen"></i> tippen,
                dann <strong>„Zum Home-Bildschirm“</strong>.</span>${later}`);
        }
    }

    function showUpdate() {
        banner("update", `<i class="bi bi-arrow-repeat pwa-banner-glyph"></i><span><strong>Neue Version verfügbar.</strong> Neu laden, um sie zu verwenden.</span>
            <button type="button" class="btn-x primary" data-pwa-update>Neu laden</button>${later}`);
    }

    // ── Service Worker ────────────────────────────────────────────────
    async function register() {
        if (!("serviceWorker" in navigator)) return; // z. B. per http://<LAN-IP> (kein sicherer Kontext)
        try {
            const reg = await navigator.serviceWorker.register("/service-worker.js", { scope: "/", updateViaCache: "none" });
            state.registration = reg;
            const offer = () => { if (reg.waiting && navigator.serviceWorker.controller) showUpdate(); };
            offer();
            reg.addEventListener("updatefound", () => {
                const worker = reg.installing;
                worker?.addEventListener("statechange", () => { if (worker.state === "installed") offer(); });
            });
            // Blazor-Seiten bleiben lange offen: beim Zurückkehren in den Vordergrund höchstens alle 30 min nachsehen.
            let lastCheck = Date.now();
            document.addEventListener("visibilitychange", () => {
                if (document.visibilityState === "visible" && Date.now() - lastCheck > 30 * 60 * 1000) {
                    lastCheck = Date.now();
                    reg.update().catch(() => { });
                }
            });
            let reloading = false;
            navigator.serviceWorker.addEventListener("controllerchange", () => {
                if (state.updateRequested && !reloading) { reloading = true; location.reload(); }
            });
        } catch (e) {
            console.warn("Service Worker konnte nicht registriert werden", e);
        }
    }

    function applyUpdate() {
        const waiting = state.registration?.waiting;
        if (!waiting) { location.reload(); return; }
        state.updateRequested = true;
        waiting.postMessage({ type: "skipWaiting" });
    }

    async function install() {
        const prompt = state.installEvent;
        if (!prompt) return;
        closeBanner(document.querySelector('.pwa-banner[data-kind="install"]'));
        prompt.prompt();
        await prompt.userChoice.catch(() => null);
        state.installEvent = null;
        flags();
    }

    // Selbstheilung: Ein kaputter Cache darf die App nie ohne CSS zurücklassen (pwa.css setzt --xk-css: 1).
    function selfHeal() {
        if (getComputedStyle(root).getPropertyValue("--xk-css").trim() === "1" || navigator.onLine === false) return;
        try { if (sessionStorage.getItem("xk-heal")) return; sessionStorage.setItem("xk-heal", "1"); } catch { return; }
        const jobs = [];
        if (navigator.serviceWorker) jobs.push(navigator.serviceWorker.getRegistrations().then(rs => Promise.all(rs.map(r => r.unregister()))));
        if (window.caches) jobs.push(caches.keys().then(ks => Promise.all(ks.filter(k => k.startsWith("xk-")).map(k => caches.delete(k)))));
        Promise.all(jobs).finally(() => location.reload());
    }

    // Delegation: funktioniert für statische Seiten (Login) und für von Blazor gerenderte Buttons.
    document.addEventListener("click", e => {
        if (!(e.target instanceof Element)) return;
        if (e.target.closest("[data-pwa-install]")) install();
        else if (e.target.closest("[data-pwa-update]")) applyUpdate();
        else if (e.target.closest("[data-pwa-dismiss]")) closeBanner(e.target.closest(".pwa-banner"));
    });

    addEventListener("beforeinstallprompt", e => {
        e.preventDefault(); // eigener Button/Banner statt der Mini-Infoleiste
        state.installEvent = e;
        flags();
        offerInstall();
    });
    addEventListener("appinstalled", () => {
        state.installEvent = null;
        closeBanner(document.querySelector('.pwa-banner[data-kind="install"]'));
        flags();
    });
    matchMedia("(display-mode: standalone)").addEventListener?.("change", flags);

    flags();
    const start = () => {
        register();
        setTimeout(selfHeal, 1500);
        if (isIos()) setTimeout(offerInstall, 1200);
    };
    if (document.readyState === "complete") start(); else addEventListener("load", start);
})();
