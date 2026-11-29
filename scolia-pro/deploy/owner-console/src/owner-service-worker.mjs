// Pas de cache de la console, pas de jeton propriétaire dans le Service Worker.
export const ownerServiceWorker = `
self.addEventListener("push",event=>{
 event.waitUntil((async()=>{
  let data;try{data=event.data.json();}catch{return;}
  if(data?.kind!=="school_registered"||typeof data.id!=="string")return;
  const windows=await self.clients.matchAll({type:"window",includeUncontrolled:true});
  for(const client of windows)if(new URL(client.url).pathname==="/console")client.postMessage({type:"scolia-school-registered",id:data.id});
  await self.registration.showNotification("SCOLIA · Nouvelle école configurée",{
   body:String(data.body||"Un établissement vient de configurer SCOLIA.").slice(0,400),
   tag:"scolia-school-"+data.id,renotify:false,
   data:{school_id:data.school_id,notification_id:data.id}
  });
 })());
});
self.addEventListener("notificationclick",event=>{
 event.notification.close();
 event.waitUntil((async()=>{
  const data=event.notification.data||{},valid=value=>typeof value==="string"&&/^[a-f0-9-]{36}$/i.test(value);
  const path="/console"+(valid(data.school_id)&&valid(data.notification_id)?"?school="+encodeURIComponent(data.school_id)+"&notification="+encodeURIComponent(data.notification_id):"");
  const target=new URL(path,self.location.origin).href;
  const windows=await self.clients.matchAll({type:"window",includeUncontrolled:true});
  const client=windows.find(item=>new URL(item.url).pathname==="/console");
  if(client){await client.navigate(target);await client.focus();}else await self.clients.openWindow(target);
 })());
});
`;
