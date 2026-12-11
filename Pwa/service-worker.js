/* XKWorkstation Service Worker.
 *
 * Der Server stellt `const VERSION` (ändert sich mit jedem Deployment) und `const PRECACHE` (die App-Shell mit
 * fingerprinted URLs) voran, siehe Pwa/PwaEndpoints.cs.
 *
 * Strategie - XKWorkstation steuert einen PC und braucht eine Anmeldung, deshalb ist nur Statisches im Cache:
 * - Shell-Dateien (CSS/JS/Icons, offline.html): pro Version vorab gecacht, cache-first. Fingerprinted URLs ändern
 *   ihren Inhalt nie, ein neues Deployment bekommt einen neuen Cache.
 * - Weitere statische Dateien (z. B. neue Fingerprints nach einem Deployment): beim ersten Abruf in den Laufzeit-Cache.
 * - Seiten: immer vom Netz, nie gecacht. Ohne Netz (oder wenn der Tunnel 502/530 meldet) kommt offline.html.
 * - Nie angefasst: alles außer GET, /_blazor (SignalR), /api, Login/Logout/Konto/Identity, fremde Origins,
 *   Antiforgery-Formulare (POST) und dieser Worker selbst. Redirects und Cookies laufen direkt über den Browser.
 * - Updates warten auf die Bestätigung im Hinweis "Neue Version verfügbar" (oder den nächsten App-Start).
 */

const STATIC_CACHE = `xk-static-${VERSION}`;
const RUNTIME_CACHE = `xk-runtime-${VERSION}`;
const OFFLINE_URL = "/offline.html";
const BYPASS = /^\/(_blazor|api|login|logout|konto|access-denied|account|identity|cdn-cgi|service-worker\.js)(\/|$)/i;
const STATIC_FILE = /\.(css|js|mjs|png|svg|ico|webp|jpe?g|gif|woff2?|ttf|webmanifest)$/i;
// Server oder Cloudflare-Tunnel nicht erreichbar.
const UNREACHABLE = new Set([502, 503, 504, 520, 521, 522, 523, 524, 525, 526, 530]);

self.addEventListener("install", event => {
    event.waitUntil((async () => {
        const cache = await caches.open(STATIC_CACHE);
        const failed = await precache(cache, PRECACHE);
        if (failed.length) console.warn(`[sw] ${failed.length} Dateien konnten nicht gecacht werden`, failed.slice(0, 10));
        // Erstinstallation: sofort übernehmen. Updates warten auf die Bestätigung der Seite (siehe "message").
        if (!self.registration.active) await self.skipWaiting();
    })());
});

self.addEventListener("activate", event => {
    event.waitUntil((async () => {
        const keys = await caches.keys();
        await Promise.all(keys
            .filter(k => k.startsWith("xk-") && k !== STATIC_CACHE && k !== RUNTIME_CACHE)
            .map(k => caches.delete(k)));
        await self.clients.claim();
    })());
});

self.addEventListener("message", event => {
    if (event.data && event.data.type === "skipWaiting") self.skipWaiting();
});

self.addEventListener("fetch", event => {
    const request = event.request;
    if (request.method !== "GET") return;
    const url = new URL(request.url);
    if (url.origin !== self.location.origin || BYPASS.test(url.pathname)) return;

    if (request.mode === "navigate") {
        event.respondWith(page(request));
        return;
    }
    // Blazor-Enhanced-Navigation und sonstige fetch()-Aufrufe der Seite laufen unverändert zum Server.
    if ((request.headers.get("accept") || "").includes("blazor-enhanced-nav")) return;
    if (STATIC_FILE.test(url.pathname)) event.respondWith(staticFile(request));
});

async function page(request) {
    try {
        // redirect: "manual" (Standard bei Navigationen) - der Browser folgt Redirects zu /login selbst.
        const response = await fetch(request);
        if (UNREACHABLE.has(response.status)) return (await offlinePage()) || response;
        return response;
    } catch {
        return (await offlinePage()) || new Response("Offline", { status: 503, headers: { "Content-Type": "text/plain; charset=utf-8" } });
    }
}

async function offlinePage() {
    return caches.match(OFFLINE_URL, { ignoreSearch: true });
}

async function staticFile(request) {
    const cached = await caches.match(request, { ignoreVary: true });
    if (cached) return cached;
    try {
        const response = await fetch(request);
        if (response.ok && response.type === "basic" && !isHtml(response)) {
            const copy = response.clone();
            storable(copy).then(r => caches.open(RUNTIME_CACHE).then(c => c.put(request, r))).catch(() => { });
        }
        return response;
    } catch (error) {
        const fallback = await caches.match(request, { ignoreSearch: true, ignoreVary: true });
        if (fallback) return fallback;
        throw error;
    }
}

async function precache(cache, urls) {
    const failed = [];
    const queue = [...new Set(urls)];
    const worker = async () => {
        while (queue.length) {
            const url = queue.shift();
            if (await cache.match(url)) continue;
            try {
                const response = await fetch(url, { cache: "no-cache", credentials: "omit" });
                if (!response.ok || response.redirected) throw new Error(String(response.status));
                await cache.put(url, await storable(response));
            } catch {
                failed.push(url);
            }
        }
    };
    await Promise.all(Array.from({ length: 4 }, worker));
    return failed;
}

/**
 * Kopie einer Antwort, die sich gefahrlos aus dem Cache wiedergeben lässt: Der Body ist bereits dekodiert, also dürfen
 * Transfer-Header (Content-Encoding: br, Content-Length des komprimierten Bodys) nicht mitwandern; Set-Cookie erst recht nicht.
 */
async function storable(response) {
    const headers = new Headers(response.headers);
    for (const name of ["content-encoding", "content-length", "transfer-encoding", "set-cookie"]) headers.delete(name);
    const body = await response.blob();
    return new Response(body, { status: response.status, statusText: response.statusText, headers });
}

function isHtml(response) {
    return (response.headers.get("content-type") || "").includes("text/html");
}

/* ── Push-Benachrichtigungen (z. B. Vorwarnung vor dem Standby der Workstation) ─────────
 * Nutzlast (JSON, siehe Services/Push/WebPushService.cs): title, body, tag, url, requireInteraction, expiresAt,
 * actions: [{ action, title, post }]. Eine Aktion mit "post" schickt einen POST an diese URL (mit Anmelde-Cookie),
 * ohne die App zu öffnen – so lässt sich der Standby direkt aus der Benachrichtigung abbrechen.
 */
self.addEventListener("push", event => {
    let data = {};
    try { data = event.data ? event.data.json() : {}; } catch { data = { title: "XKWorkstation", body: event.data && event.data.text() }; }
    const actions = Array.isArray(data.actions) ? data.actions : [];
    event.waitUntil(self.registration.showNotification(data.title || "XKWorkstation", {
        body: data.body || "",
        tag: data.tag || undefined,
        renotify: !!data.tag,
        requireInteraction: !!data.requireInteraction,
        icon: "/icons/icon-192.png",
        badge: "/icons/icon-192.png",
        vibrate: [200, 100, 200],
        actions: actions.map(a => ({ action: a.action, title: a.title })),
        data: { url: data.url || "/", actions, expiresAt: data.expiresAt || null },
    }));
});

self.addEventListener("notificationclick", event => {
    const note = event.notification;
    const data = note.data || {};
    const action = (data.actions || []).find(a => a.action === event.action);
    note.close();
    event.waitUntil((async () => {
        if (action && action.post) {
            try {
                const response = await fetch(action.post, { method: "POST", credentials: "same-origin", headers: { "Content-Type": "application/json" }, body: "{}" });
                if (response.ok) {
                    await self.registration.showNotification("Abgebrochen", { body: "Die Workstation bleibt an.", tag: note.tag || undefined, icon: "/icons/icon-192.png" });
                    return;
                }
            } catch { /* fällt auf das Öffnen der App zurück */ }
        }
        const url = new URL(data.url || "/", self.location.origin).href;
        const clients = await self.clients.matchAll({ type: "window", includeUncontrolled: true });
        const open = clients.find(c => c.url.startsWith(self.location.origin));
        if (open) {
            await open.focus();
            if (open.url !== url && "navigate" in open) await open.navigate(url);
        } else {
            await self.clients.openWindow(url);
        }
    })());
});
