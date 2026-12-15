'use client';
import {useState,type FormEvent} from 'react';
import Link from 'next/link';
type Result={id:string;nom:string;postnom:string;prenom:string;anonymous_code:string|null;promotion:string|null};
export function LearnerSearch(){
 const [q,setQ]=useState(''),[results,setResults]=useState<Result[]|null>(null),[busy,setBusy]=useState(false),[message,setMessage]=useState('');
 async function search(e:FormEvent){e.preventDefault();setBusy(true);setMessage('');setResults(null);try{
  const r=await fetch('/api/learner-search',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({q})});
  const d=await r.json();if(!r.ok){setMessage(d.error||'Recherche impossible.');return;}setResults(d.items);if(d.more)setMessage('Plus de 50 résultats : précisez votre recherche.');
 }catch{setMessage('Connexion indisponible.');}finally{setBusy(false);}}
 return <details><summary>Recherche nominative</summary><form onSubmit={search}><label>Nom, prénom, code ou téléphone<input value={q} onChange={e=>{setQ(e.target.value);setResults(null);}} minLength={2} maxLength={100} required autoComplete="off"/></label><button disabled={busy}>{busy?'Recherche…':'Rechercher'}</button></form><p role="status">{message}</p>{results&&<div className="table-scroll"><table><thead><tr><th>Code anonyme</th><th>Nom complet</th><th>Promotion</th></tr></thead><tbody>{results.map(r=><tr key={r.id}><td>{r.anonymous_code??'À attribuer'}</td><td><Link href={'/apprenants/'+r.id}>{r.nom} {r.postnom} {r.prenom}</Link></td><td>{r.promotion??'—'}</td></tr>)}</tbody></table>{!results.length&&<p>Aucun résultat.</p>}</div>}</details>;
}
