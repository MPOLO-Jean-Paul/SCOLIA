'use client';
import {useEffect,useState} from 'react';
import {MapPin,Camera,Bell,FileDown} from '../access-icons';
type PermissionKey='geolocation'|'camera'|'notifications';
const names:Record<string,string>={granted:'Autorisée',denied:'Refusée',prompt:'À autoriser',unknown:'À vérifier',unsupported:'Non disponible'};
export function DevicePermissions(){
 const [states,setStates]=useState<Record<PermissionKey,string>>({geolocation:'unknown',camera:'unknown',notifications:'unknown'}),[msg,setMsg]=useState(''),[busy,setBusy]=useState(false);
 async function refresh(){
 const values=await Promise.all((['geolocation','camera','notifications'] as PermissionKey[]).map(async k=>{
 if(k==='notifications')return [k,typeof Notification==='undefined'?'unsupported':Notification.permission==='default'?'prompt':Notification.permission];
 if(k==='geolocation'&&!navigator.geolocation||k==='camera'&&!navigator.mediaDevices?.getUserMedia)return [k,'unsupported'];
 try{return [k,(await navigator.permissions.query({name:k as PermissionName})).state];}catch{return [k,'unknown'];}
 }));setStates(Object.fromEntries(values) as Record<PermissionKey,string>);
 }
 useEffect(()=>{void refresh();window.addEventListener('focus',refresh);return()=>window.removeEventListener('focus',refresh);},[]);
 async function request(k:PermissionKey){setBusy(true);setMsg('');
 try{
 if(k==='geolocation'){await new Promise<void>((resolve,reject)=>navigator.geolocation.getCurrentPosition(()=>resolve(),reject,{enableHighAccuracy:true,maximumAge:0,timeout:20000}));setMsg('Localisation disponible. Aucune coordonnée conservée par ce test.');}
 if(k==='camera'){const stream=await navigator.mediaDevices.getUserMedia({video:{facingMode:{ideal:'environment'}},audio:false});stream.getTracks().forEach(t=>t.stop());setMsg('Caméra disponible. Aucune image enregistrée.');}
 if(k==='notifications'){const result=await Notification.requestPermission();setMsg(result==='granted'?'Notifications autorisées. Les alertes distantes seront disponibles après intégration du service Push.':'Autorisation non accordée.');}
 }catch{setMsg('Autorisation indisponible ou refusée. Vérifiez les réglages du navigateur et d’Android.');}finally{await refresh();setBusy(false);}
 }
 const entries=[{key:'geolocation' as const,title:'Localisation précise',desc:'Pointage dans la concession de l’établissement.',Icon:MapPin},{key:'camera' as const,title:'Caméra',desc:'Lecture des QR Codes des cartes et reçus.',Icon:Camera},{key:'notifications' as const,title:'Notifications',desc:'Autorisation facultative ; service Push non encore raccordé.',Icon:Bell}];
 return <section id="appareil"><h2>Autorisations de cet appareil</h2><p>Les autorisations sont demandées uniquement à votre initiative. Vous pouvez les retirer depuis les paramètres Android ou les paramètres du site.</p>{entries.map(({key,title,desc,Icon})=><div className="permission-row" key={key}><Icon size={22}/><div><h3>{title}</h3><p>{desc}</p><small>{names[states[key]]??states[key]}</small></div><button disabled={busy||states[key]==='unsupported'} onClick={()=>request(key)}>{states[key]==='granted'?'Vérifier':'Autoriser'}</button></div>)}<div className="permission-row"><FileDown size={22}/><div><h3>Documents</h3><p>PDF et Excel enregistrés via le gestionnaire de téléchargements du navigateur. Aucun accès global aux fichiers demandé.</p></div></div><p role="status">{msg}</p></section>;
}
