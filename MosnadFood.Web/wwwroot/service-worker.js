// Mosnad Food PWA Service Worker
// Security & Blazor Interactive Server invariants:
// 1. NEVER cache authenticated pages, financial responses, API payloads, or JWTs.
// 2. NEVER intercept Blazor SignalR /_blazor, /_framework, /auth, or /api routes.
// 3. Only pre-cache the public offline fallback page and public brand manifest/icons.

const CACHE_NAME = "mosnadfood-pwa-static-v1";
const OFFLINE_URL = "/offline.html";
const PUBLIC_STATIC_ALLOWLIST = new Set([
    OFFLINE_URL,
    "/manifest.webmanifest",
    "/icons/icon-192.png",
    "/icons/icon-512.png",
    "/icons/icon-maskable-512.png",
    "/icons/apple-touch-icon.png",
    "/icons/icon.svg"
]);

self.addEventListener("install", (event) => {
    event.waitUntil(
        caches.open(CACHE_NAME)
            .then((cache) => cache.addAll(Array.from(PUBLIC_STATIC_ALLOWLIST)))
            .then(() => self.skipWaiting())
    );
});

self.addEventListener("activate", (event) => {
    event.waitUntil(
        caches.keys()
            .then((keys) => Promise.all(
                keys
                    .filter((key) => key.startsWith("mosnadfood-pwa-") && key !== CACHE_NAME)
                    .map((key) => caches.delete(key))
            ))
            .then(() => self.clients.claim())
    );
});

self.addEventListener("fetch", (event) => {
    const request = event.request;
    if (request.method !== "GET") {
        return;
    }

    const url = new URL(request.url);
    if (url.origin !== self.location.origin) {
        return;
    }

    // Never intercept Blazor SignalR, framework bundles, auth endpoints, or APIs.
    if (url.pathname.startsWith("/_blazor") ||
        url.pathname.startsWith("/_framework") ||
        url.pathname.startsWith("/auth") ||
        url.pathname.startsWith("/api")) {
        return;
    }

    // Navigation always requires live server response; fall back to offline.html only on network failure.
    if (request.mode === "navigate") {
        event.respondWith(
            fetch(request).catch(async () => {
                const cache = await caches.open(CACHE_NAME);
                return (await cache.match(OFFLINE_URL)) || Response.error();
            })
        );
        return;
    }

    // Serve only strictly allowlisted public branding assets from cache when available.
    if (PUBLIC_STATIC_ALLOWLIST.has(url.pathname)) {
        event.respondWith(
            caches.match(url.pathname).then((cached) => cached || fetch(request))
        );
    }
});
