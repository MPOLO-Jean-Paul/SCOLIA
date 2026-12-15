import Link from 'next/link';
import {redirect,notFound} from 'next/navigation';
import {currentAccount} from '../../../lib/auth';
import {financeRoles} from '../../../lib/finance';
import {cashToday} from '../../../lib/cash';
import {db} from '../../../lib/db';
import {Form} from '../../forms';
import {CoverageForm} from './coverage-form';
export const dynamic='force-dynamic';
export default async function CoveragePage({searchParams}:{searchParams:Promise<{enrollment?:string}>}){
 const a=await currentAccount();if(!a)redirect('/');if(!financeRoles.includes(a.role))notFound();
 const i=a.institution_id,p=await searchParams,id=typeof p.enrollment==='string'?p.enrollment:'';
 const {rows:[en]}=await db().query('SELECT e.id,l.nom,l.postnom,l.prenom,e.anonymous_code,y.closed,s.currency_symbol FROM enrollments e JOIN learners l ON l.institution_id=e.institution_id AND l.id=e.learner_id JOIN academic_years y ON y.institution_id=e.institution_id AND y.id=e.year_id JOIN institutions s ON s.id=e.institution_id WHERE e.institution_id=$1 AND e.id::text=$2',[i,id]);if(!en)notFound();
 const [records,lines]=await Promise.all([db().query('SELECT s.id,s.mode,s.sponsor_name,s.reason,s.effective_from::text,s.active,s.end_reason FROM sponsorships s WHERE s.institution_id=$1 AND s.enrollment_id=$2 ORDER BY s.created_at DESC',[i,en.id]),db().query('SELECT fee_id,fee_kind,label,amount,paid,covered,remaining FROM enrollment_fee_lines WHERE institution_id=$1 AND enrollment_id=$2 ORDER BY due_date',[i,en.id])]);
 return <div className="workspace"><main><Link href={'/finance?enrollment='+en.id+'#compte'}>Retour au compte financier</Link><h1>Prises en charge</h1><p>{en.nom} {en.postnom} {en.prenom} · {en.anonymous_code??'Code à attribuer'}</p><section><h2>Situation actuelle</h2><div className="table-scroll"><table><thead><tr><th>Rubrique</th><th>Tarif</th><th>Payé</th><th>Couvert</th><th>Reste</th></tr></thead><tbody>{lines.rows.map(l=><tr key={l.fee_kind+l.fee_id}><td>{l.label}</td><td>{l.amount}</td><td>{l.paid}</td><td>{l.covered}</td><td>{l.remaining}</td></tr>)}</tbody></table></div><p>Montants en {en.currency_symbol}. Une prise en charge n’est pas une recette de caisse.</p></section>{!en.closed&&<section><h2>Nouvelle prise en charge</h2><CoverageForm id={en.id} today={cashToday()} symbol={en.currency_symbol} lines={lines.rows.filter(l=>l.fee_kind==='Mensualite').map(l=>({fee_id:l.fee_id,label:l.label,remaining:l.remaining}))}/></section>}<section><h2>Historique</h2>{records.rows.map(r=><article key={r.id}><h3>{r.sponsor_name} — {r.mode==='Complete'?'Complète':'Partielle'}</h3><p>{r.effective_from} · {r.reason} · {r.active?'Active':'Terminée'}</p>{!r.active&&<p>Motif de fin : {r.end_reason}</p>}{r.active&&!en.closed&&<details><summary>Terminer la prise en charge</summary><p>Les montants non payés redeviennent exigibles selon leur échéance.</p><Form action="sponsorship-end" label="Confirmer la fin" hidden={{id:r.id}} fields={[{name:'reason',label:'Motif'}]}/></details>}</article>)}{!records.rows.length&&<p>Aucune prise en charge.</p>}</section></main></div>;
}
