'use client';
import {useEffect,useRef,useState} from 'react';
import {useRouter} from 'next/navigation';
type Fix={latitude:number;longitude:number;accuracy:number;measuredAt:number};
function locate():Promise<Fix>{
 return new Promise((resolve,reject)=>{
  if(!navigator.geolocation){reject(new Error('Localisation indisponible dans ce navigateur.'));return;}
  navigator.geolocation.getCurrentPosition(p=>resolve({latitude:p.coords.latitude,longitude:p.coords.longitude,accuracy:p.coords.accuracy,measuredAt:p.timestamp}),e=>reject(new Error(e.code===1?'Autorisez la localisation précise dans les paramètres du téléphone.':e.code===3?'Localisation trop lente. Réessayez à ciel ouvert.':'Position introuvable. Activez la localisation.')),{enableHighAccuracy:true,maximumAge:0,timeout:20000});
 });
}
async function send(action:string,payload:object){
 const response=await fetch('/api/'+action,{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(payload)});
 const result=await response.json();
 if(!response.ok)throw new Error(result.error??'Pointage indisponible.');
}
export function GeofenceSetup({configured,radius:initial,revision}:{configured:boolean;radius:number;revision:number}){
 const [radius,setRadius]=useState(initial),[password,setPassword]=useState(''),[confirm,setConfirm]=useState(false),[busy,setBusy]=useState(false),[msg,setMsg]=useState('');
 const router=useRouter();
 async function configure(){
  setBusy(true);setMsg('');
  try{const fix=await locate();await send('staff-geofence-configure',{...fix,radius,password,confirm:'yes'});setMsg('Zone enregistrée. Précision du point : '+fix.accuracy.toFixed(1)+' m.');setPassword('');setConfirm(false);router.refresh();}
  catch(e){setMsg(e instanceof Error?e.message:'Configuration impossible.');}finally{setBusy(false);}
 }
 return <section><h2>Zone GPS de l’établissement</h2><p>{configured?'Zone active · '+initial+' m · révision '+revision:'Zone non configurée : aucun pointage autorisé.'}</p><p>Placez-vous au point de référence de l’école et activez la localisation précise. Le rayon ne peut pas dépasser 50 mètres.</p><label>Rayon autorisé (m)<input type="number" min="15" max="50" step="1" value={radius} onChange={e=>setRadius(Number(e.target.value))}/></label><label>Mot de passe administrateur<input type="password" autoComplete="current-password" value={password} onChange={e=>setPassword(e.target.value)} maxLength={128}/></label><label><input type="checkbox" checked={confirm} onChange={e=>setConfirm(e.target.checked)}/> Je suis au point de référence de l’établissement et je confirme le changement.</label><button type="button" disabled={busy||!confirm||!password||!Number.isInteger(radius)||radius<15||radius>50} onClick={configure}>{busy?'Localisation et validation…':'Enregistrer la position GPS'}</button><p role="status">{msg}</p></section>;
}
export function MobileCheckin({staffId,configured,radius}:{staffId:string;configured:boolean;radius:number}){
 const [busy,setBusy]=useState(false),[allowed,setAllowed]=useState(false),[choice,setChoice]=useState(''),[msg,setMsg]=useState('');
 const router=useRouter();const inFlight=useRef(false);
 useEffect(()=>{if(!allowed)return;const timer=setTimeout(()=>{setAllowed(false);setChoice('');setMsg('Vérifiez de nouveau votre position.');},30000);return ()=>clearTimeout(timer);},[allowed]);
 async function verify(){
  if(inFlight.current)return;inFlight.current=true;setBusy(true);setAllowed(false);setChoice('');setMsg('');
  try{const fix=await locate();await send('staff-location-check',{staff_id:staffId,...fix});setAllowed(true);setMsg('Vous êtes dans la zone autorisée. Choisissez votre présence.');}
  catch(e){setMsg(e instanceof Error?e.message:'Position non vérifiée.');}finally{inFlight.current=false;setBusy(false);}
 }
 async function sign(){
  if(inFlight.current||!allowed||!choice)return;inFlight.current=true;
  setBusy(true);setMsg('');
  try{const fix=await locate();await send('staff-sign',{staff_id:staffId,kind:choice,...fix});setAllowed(false);setChoice('');setMsg('Pointage enregistré.');router.refresh();}
  catch(e){setAllowed(false);setChoice('');setMsg(e instanceof Error?e.message:'Pointage non enregistré.');}finally{inFlight.current=false;setBusy(false);}
 }
 return <section className="mobile-checkin-panel"><h3>Mon pointage depuis le téléphone</h3><p>{configured?'Zone autorisée : '+radius+' m autour du point de référence. La position est demandée seulement lors du pointage.':'Pointage bloqué : zone GPS non configurée.'}</p><p className="checkin-step" role="status" aria-live="polite">{!configured?'Configuration requise':busy?'Vérification en cours…':!allowed?'1. Vérifier ma position':!choice?'2. Choisir mon statut':'3. Confirmer ma déclaration'}</p><button type="button" disabled={busy||!configured} onClick={verify}>{busy?'Vérification…':'Vérifier ma position'}</button>{allowed&&<fieldset className="checkin-options" disabled={busy}><legend>Déclaration de présence</legend><label><input type="radio" name="attendance-choice" value="Present" checked={choice==='Present'} onChange={()=>setChoice('Present')}/> Présent</label><label><input type="radio" name="attendance-choice" value="Absent" checked={choice==='Absent'} onChange={()=>setChoice('Absent')}/> Absent</label><button type="button" disabled={busy||!choice} onClick={sign}>Valider le pointage</button></fieldset>}<p role="status">{msg}</p></section>;
}
