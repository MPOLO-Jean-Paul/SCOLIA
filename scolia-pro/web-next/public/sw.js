// No authenticated data or documents are cached, even while offline.
self.addEventListener('install',()=>self.skipWaiting());
self.addEventListener('activate',e=>e.waitUntil(self.clients.claim()));
self.addEventListener('fetch',e=>{
 if(e.request.mode==='navigate'&&new URL(e.request.url).origin===self.location.origin){
 // Preserve the requested same-origin URL, without rendering any query or private data.
 const retryUrl=e.request.url.replace(/&/g,'&amp;').replace(/"/g,'&quot;').replace(/</g,'&lt;').replace(/>/g,'&gt;');
 e.respondWith(fetch(e.request,{cache:'no-store'}).catch(()=>new Response('<!doctype html><html lang="fr"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><meta name="theme-color" content="#131722"><title>SCOLIA hors connexion</title><style>body{font:16px system-ui;margin:0;background:#f8fafd;color:#1f1f1f}header{padding:18px;background:white;border-bottom:1px solid #ddd}main{max-width:420px;margin:48px auto;padding:24px}a{display:inline-block;padding:12px 20px;background:#0b57d0;color:white;border-radius:24px;text-decoration:none}@media(prefers-color-scheme:dark){body{background:#131314;color:#e3e3e3}header{background:#1e1f20}}</style><header>SCOLIA Pro</header><main><h1>Connexion indisponible</h1><p>Reconnectez-vous à Internet pour accéder aux données de votre établissement. Vérifiez le journal après reconnexion si une opération était en cours.</p><a href="'+retryUrl+'">Réessayer cette page</a></main></html>',{status:503,headers:{'Content-Type':'text/html; charset=utf-8','Cache-Control':'no-store','Referrer-Policy':'no-referrer'}})));
 }
});
