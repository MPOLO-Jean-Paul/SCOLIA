'use client';
import {useState,type FormEvent} from 'react';
import {useRouter} from 'next/navigation';
type Line={fee_id:string;label:string;remaining:string};
export function CoverageForm({id,today,lines,symbol}:{id:string;today:string;lines:Line[];symbol:string}){
 const [mode,setMode]=useState('PartielleMensuelle'),[amounts,setAmounts]=useState<Record<string,string>>({}),[busy,setBusy]=useState(false),[msg,setMsg]=useState('');const router=useRouter();
 async function submit(e:FormEvent<HTMLFormElement>){e.preventDefault();const form=e.currentTarget;setBusy(true);setMsg('');try{
  const data={...Object.fromEntries(new FormData(form)),enrollment_id:id,mode,lines:mode==='Complete'?[]:Object.entries(amounts).filter(([,v])=>v.trim()!=='').map(([period_id,amount])=>({period_id,amount}))};
  const r=await fetch('/api/sponsorship-create',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(data)});const d=await r.json();if(!r.ok){setMsg(d.error||'Enregistrement impossible.');return;}form.reset();setAmounts({});setMsg('Prise en charge enregistrée.');router.refresh();
 }catch{setMsg('Connexion interrompue. Vérifiez les prises en charge existantes avant de réessayer.');}finally{setBusy(false);}}
 return <form onSubmit={submit}><fieldset disabled={busy}><label>Type<select value={mode} onChange={e=>setMode(e.target.value)}><option value="PartielleMensuelle">Partielle mensuelle</option><option value="Complete">Complète</option></select></label><label>Garant ou organisme<input name="sponsor_name" maxLength={160} required/></label><label>Motif<textarea name="reason" maxLength={1000} required/></label><label>Date de décision<input name="effective_from" type="date" defaultValue={today} max={today} required/></label>{mode==='Complete'?<p>La couverture porte sur le reste de toutes les rubriques, sans modifier les reçus antérieurs.</p>:<><p>Indiquez un montant par mensualité. Laissez vide les mois non couverts.</p>{lines.filter(l=>Number(l.remaining)>0).map(l=><label key={l.fee_id}>{l.label} — reste {l.remaining} {symbol}<input inputMode="decimal" pattern="[0-9]+([.][0-9]{1,2})?" value={amounts[l.fee_id]??''} onChange={e=>setAmounts(v=>({...v,[l.fee_id]:e.target.value}))}/></label>)}</>}</fieldset><button disabled={busy}>{busy?'Enregistrement…':'Enregistrer la prise en charge'}</button><p role="status">{msg}</p></form>;
}
