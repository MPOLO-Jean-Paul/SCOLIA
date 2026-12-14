export const ownerNotificationsHtml = icon => `
<section class="panel" id="notificationsPanel" aria-labelledby="notificationsTitle">
 <h2 id="notificationsTitle">${icon}Notifications <span id="notificationCount" class="owner-count" aria-label="Notifications non lues">0</span></h2>
 <p class="info">Les écoles apparaissent automatiquement après leur configuration et leur connexion à Internet.</p>
 <div class="toolbar"><button id="pushToggle" class="secondary">Activer les alertes sur cet appareil</button>
 <button id="notificationsRead" class="secondary">Marquer ces alertes comme lues</button></div>
 <p id="pushStatus" class="info" role="status">Les alertes système sont facultatives et nécessitent l’autorisation du navigateur.</p>
 <p id="notificationStatus" class="info" role="status" aria-live="polite"></p>
 <ul id="notificationList" class="owner-notifications" aria-label="Dernières notifications"></ul>
</section>`;

// Inclus dans la même fermeture que l'API et sa session : aucun secret n'est stocké.
export const ownerNotificationsScript = `
let notificationTimer=null,notificationLease=null,notificationSignature=null,notificationRows=[],lastRegistryRefresh=0;
function stopNotifications(){
 clearInterval(notificationTimer);notificationTimer=null;notificationLease=null;notificationSignature=null;notificationRows=[];
 $("notificationList").replaceChildren();$("notificationCount").textContent="0";$("notificationStatus").textContent="";
}
function renderNotifications(value){
 notificationRows=value.notifications||[];
 $("notificationCount").textContent=String(value.unread||0);
 $("notificationsRead").disabled=!notificationRows.some(item=>!item.read_at);
 $("notificationList").replaceChildren();
 for(const item of notificationRows){
  const row=document.createElement("li"),button=document.createElement("button");
  button.className="secondary owner-notification";button.dataset.unread=String(!item.read_at);
  const title=document.createElement("strong"),detail=document.createElement("span"),date=document.createElement("small");
  title.textContent=item.school_name;detail.textContent=item.body;
  date.textContent=new Date(item.created_at).toLocaleString("fr");
  button.append(title,detail,date);
  button.onclick=guarded(button,async()=>{
   await openSchool(item.school_id);
   await request("/api/v1/owner/notifications/read","POST",{ids:[item.id]});await loadNotifications();
  });
  row.append(button);$("notificationList").append(row);
 }
 $("notificationStatus").textContent=notificationRows.length?"Les 50 dernières notifications au maximum.":"Aucune nouvelle école pour le moment.";
}
async function loadNotifications(){
 if(!secret||notificationLease)return;
 const lease={},ticket=session;notificationLease=lease;
 try{
  const value=await request("/api/v1/owner/notifications");
  if(ticket!==session)return;
  const signature=(value.notifications||[]).map(item=>item.id).join("|");
  const changed=notificationSignature!==null&&signature!==notificationSignature;
  notificationSignature=signature;renderNotifications(value);
  if(changed||Date.now()-lastRegistryRefresh>60000){await reload();lastRegistryRefresh=Date.now();}
 }catch(error){if(ticket===session&&error.name!=="AbortError")$("notificationStatus").textContent="Actualisation interrompue. Reprise automatique dès que la connexion revient.";}
 finally{if(notificationLease===lease)notificationLease=null;}
}
async function localPushState(){
 if(!("serviceWorker" in navigator)||!("PushManager" in window)||!("Notification" in window)||!isSecureContext){
  $("pushToggle").disabled=true;$("pushStatus").textContent="Les alertes système ne sont pas disponibles dans ce navigateur. Le suivi reste actif dans la console ouverte.";return null;
 }
 const registration=await navigator.serviceWorker.getRegistration("/console");
 const subscription=await registration?.pushManager.getSubscription();
 $("pushToggle").textContent=subscription?"Désactiver les alertes sur cet appareil":"Activer les alertes sur cet appareil";
 $("pushStatus").textContent=subscription?"Alertes système activées sur cet appareil, même lorsque la console est fermée.":Notification.permission==="denied"?"Alertes bloquées. Autorisez les notifications pour ce site dans les paramètres du navigateur.":"Recevez une alerte à chaque nouvelle école, même lorsque la console est fermée.";
 return subscription;
}
function startNotifications(){
 lastRegistryRefresh=Date.now();void loadNotifications();void localPushState().catch(()=>{});
 notificationTimer=setInterval(()=>{if(document.visibilityState==="visible")void loadNotifications();},20000);
}
$("pushToggle").onclick=async()=>{
 const ticket=session;
 // La demande du navigateur doit suivre directement le clic de l'administrateur.
 const permission=Notification.permission==="default"?await Notification.requestPermission():Notification.permission;
 if(ticket!==session)throw sessionEnded();
 const existing=await localPushState();
 if(existing){
  const bytes=await crypto.subtle.digest("SHA-256",new TextEncoder().encode(existing.endpoint));
  const id=Array.from(new Uint8Array(bytes),value=>value.toString(16).padStart(2,"0")).join("");
  await request("/api/v1/owner/notifications/push/"+id,"DELETE");await existing.unsubscribe();await localPushState();return;
 }
 if(permission!=="granted"){await localPushState();return;}
 const keys=await request("/api/v1/owner/notifications/push/key");
 const registration=await navigator.serviceWorker.register("/console/sw.js",{scope:"/console",updateViaCache:"none"});
 await navigator.serviceWorker.ready;
 if(ticket!==session)throw sessionEnded();
 const raw=atob(keys.public_key.replace(/-/g,"+").replace(/_/g,"/"));
 const subscription=await registration.pushManager.subscribe({userVisibleOnly:true,applicationServerKey:Uint8Array.from(raw,c=>c.charCodeAt(0))});
 if(ticket!==session){await subscription.unsubscribe();throw sessionEnded();}
 try{await request("/api/v1/owner/notifications/push","POST",{subscription:subscription.toJSON(),public_key:keys.public_key});}
 catch(error){await subscription.unsubscribe();throw error;}
 await localPushState();
};
$("notificationsRead").onclick=async()=>{
 const ids=notificationRows.filter(item=>!item.read_at).map(item=>item.id);if(!ids.length)return;
 await request("/api/v1/owner/notifications/read","POST",{ids});await loadNotifications();
};
document.addEventListener("visibilitychange",()=>{if(secret&&document.visibilityState==="visible")void loadNotifications();});
if("serviceWorker" in navigator)navigator.serviceWorker.addEventListener("message",event=>{
 if(event.data?.type==="scolia-school-registered"&&secret)void loadNotifications();
});
`;
