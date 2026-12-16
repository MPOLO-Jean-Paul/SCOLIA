'use client';
import {useRef,useState,type FormEvent} from 'react';
import {useRouter} from 'next/navigation';
export function CardProfile({profile}:{profile:Record<string,string>;configured:boolean}){
 const [busy,setBusy]=useState(false),[message,setMessage]=useState(''),lock=useRef(false),router=useRouter();
 async function submit(e:FormEvent<HTMLFormElement>){e.preventDefault();if(lock.current)return;lock.current=true;setBusy(true);setMessage('');try{const res=await fetch('/api/card-profile',{method:'POST',body:new FormData(e.currentTarget)});const d=await res.json();setMessage(res.ok?'Profil des cartes enregistré.':d.error??'Enregistrement impossible.');if(res.ok)router.refresh();}catch{setMessage('Connexion interrompue. Vérifiez le profil avant de réessayer.');}finally{lock.current=false;setBusy(false);}}
 const labels:Record<string,string>={institute:'Nom sur la carte',ministry:'Ministère',direction:'Direction',division:'Division',address:'Adresse',city_zone:'Ville / zone',country:'Pays',email:'Courriel',website:'Site Internet'};
 return <details className="guided-disclosure" id="profil-cartes"><summary>Identité graphique des cartes d’accès</summary><p>Le modèle natif exige le logo officiel de votre établissement. Les mentions laissées vides utilisent les coordonnées de l’établissement lorsqu’elles existent.</p><form onSubmit={submit}><label>Logo officiel<input name="logo" type="file" accept="image/png,image/jpeg,image/webp"/></label>{Object.entries(labels).map(([k,label])=><label key={k}>{label}<input name={k} defaultValue={profile[k]??''} maxLength={180}/></label>)}<button disabled={busy}>{busy?'Enregistrement…':'Enregistrer le profil des cartes'}</button><p role="status">{message}</p></form></details>;
}
