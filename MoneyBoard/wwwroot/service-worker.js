// 旧 service worker の撤去専用（#173）。アプリは登録しないが、旧版が残る端末の更新チェックは
// この URL を取りに来るため、ファイルは残す。開いている画面は再読込しない。
self.addEventListener('install', () => self.skipWaiting());

self.addEventListener('activate', event => event.waitUntil(onActivate()));

async function onActivate() {
    const cacheKeys = await caches.keys();
    await Promise.all(cacheKeys
        .filter(key => key.startsWith('offline-cache-'))
        .map(key => caches.delete(key)));
    await self.registration.unregister();
}
