'use client';
import {useEffect,useRef,useState,type FormEvent} from 'react';
import Link from 'next/link';
import {ChevronRight,UserRound,Search} from './access-icons';
type Result={id:string;nom:string;postnom:string;prenom:string;anonymous_code:string|null;promotion:string|null};
export function LearnerSearch(){
 const [q,setQ]=useState(''),[results,setResults]=useState<Result[]|null>(null),[busy,setBusy]=useState(false),[message,setMessage]=useState('');
 const pending=useRef<AbortController|null>(null);
 useEffect(()=>()=>pending.current?.abort(),[]);
 function change(value:string){
  pending.current?.abort();pending.current=null;
  setQ(value);setResults(null);setMessage('');setBusy(false);
 }
 async function search(e:FormEvent){
  e.preventDefault();const term=q.trim();if(term.length<2){setMessage('Saisissez au moins deux caractères.');return;}
  pending.current?.abort();const controller=new AbortController();pending.current=controller;
  setBusy(true);setMessage('Recherche en cours…');setResults(null);
  try{
   const r=await fetch('/api/learner-search',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({q:term}),signal:controller.signal});
   const d=await r.json();if(pending.current!==controller||controller.signal.aborted)return;
   if(!r.ok){setMessage(d.error||'Recherche impossible. Réessayez.');return;}
   if(!Array.isArray(d.items)){setMessage('Réponse inattendue. Réessayez.');return;}
   setResults(d.items);setMessage(d.more?'Plus de 50 résultats : précisez votre recherche.':d.items.length===0?'Aucun résultat. Vérifiez l’orthographe ou essayez un autre critère.':d.items.length===1?'1 résultat trouvé.':d.items.length+' résultats trouvés.');
  }catch{if(pending.current===controller&&!controller.signal.aborted)setMessage('Connexion indisponible. Réessayez.');}
  finally{if(pending.current===controller){pending.current=null;setBusy(false);}}
 }
 return <details className="guided-disclosure learner-search-panel" open><summary>Recherche nominative <small>Retrouver un dossier</small></summary><form className="filter-toolbar" onSubmit={search} aria-busy={busy}><label>Nom, prénom, code ou téléphone<span className="search-input"><Search size={18} aria-hidden="true"/><input value={q} onChange={e=>change(e.target.value)} minLength={2} maxLength={100} required autoComplete="off" placeholder="Ex. nom ou code anonyme"/></span></label><button disabled={busy||q.trim().length<2}>{busy?'Recherche…':'Rechercher'}</button>{q&&<button className="secondary-action" type="button" onClick={()=>change('')}>Effacer</button>}</form><p role="status" aria-live="polite">{message}</p>{results&&results.length>0&&<div role="region" aria-label="Résultats de la recherche nominative"><div className="learner-desktop table-scroll"><table><thead><tr><th>Code anonyme</th><th>Nom complet</th><th>Promotion</th></tr></thead><tbody>{results.map(r=><tr key={r.id}><td>{r.anonymous_code??'À attribuer'}</td><td><Link href={'/apprenants/'+r.id} prefetch={false}>{r.nom} {r.postnom} {r.prenom}</Link></td><td>{r.promotion??'—'}</td></tr>)}</tbody></table></div><div className="learner-phone">{results.map(r=><Link href={'/apprenants/'+r.id} prefetch={false} className="student-card" key={r.id}><span className="student-avatar"><UserRound size={22} aria-hidden="true"/></span><span className="student-info"><strong>{r.nom} {r.postnom} {r.prenom}</strong><small>{r.promotion??'Non inscrit'} · {r.anonymous_code??'Code à attribuer'}</small></span><ChevronRight size={21} aria-hidden="true"/></Link>)}</div></div>}</details>;
}
