// Network only for authenticated pages/API. No sensitive data persisted.
self.addEventListener('install',()=>self.skipWaiting());
self.addEventListener('activate',e=>e.waitUntil(self.clients.claim()));
self.addEventListener('fetch',e=>{
 if(e.request.mode==='navigate'&&new URL(e.request.url).origin===self.location.origin){
  e.respondWith(fetch(e.request).catch(()=>new Response('<!doctype html><html lang="fr"><meta charset="utf-8"><meta name="viewport" content="width=device-width"><title>SCOLIA hors connexion</title><h1>Connexion indisponible</h1><p>Reconnectez-vous à Internet pour accéder aux données de votre établissement.</p><a href="/">Réessayer</a></html>',{headers:{'Content-Type':'text/html; charset=utf-8','Cache-Control':'no-store'}})));
 }
});
