import Link from 'next/link';
import {redirect,notFound} from 'next/navigation';
import {currentAccount} from '../../../../lib/auth';
import {financeRoles} from '../../../../lib/finance';
import {Form} from '../../../forms';
import {db} from '../../../../lib/db';
export const dynamic='force-dynamic';
export default async function Receipt({params}:{params:Promise<{id:string}>}){
 const a=await currentAccount();if(!a)redirect('/');if(!financeRoles.includes(a.role))notFound();
 const {id}=await params;const {rows:[r]}=await db().query(`SELECT r.number,r.payment_date::text,r.amount,r.method,r.status,r.snapshot,r.cancelled_at::text,r.cancellation_reason,coalesce(r.snapshot->>'cancelled_by',a.name) AS cancelled_by FROM receipts r LEFT JOIN accounts a ON a.institution_id=r.institution_id AND a.id=r.cancelled_by WHERE r.institution_id=$1 AND r.id::text=$2`,[a.institution_id,id]);if(!r)notFound();
 const s=r.snapshot;
 return <div className="workspace"><main><Link href="/finance">Retour aux encaissements</Link><h1>Reçu {r.number}</h1><section><h2>{s.institution}</h2><p>{r.payment_date} — {r.status}</p><p>{s.learner} · {s.promotion} · {s.year}</p><p>Code anonyme : {s.anonymous_code??'—'}</p><p>Caissier : {s.cashier} · Mode : {r.method}</p><table><thead><tr><th>Rubrique</th><th>Montant</th></tr></thead><tbody>{s.allocations.map((l:{id:string;kind:string;label:string;amount:string})=><tr key={l.kind+l.id}><td>{l.label}</td><td>{l.amount} {s.symbol}</td></tr>)}</tbody></table><h2>Total : {r.amount} {s.symbol}</h2><p>Solde à l’émission : {s.balance_after == null ? 'indisponible' : s.balance_after+' '+s.symbol}</p>{r.status==='Annule'?<p role="status">Annulé le {r.cancelled_at} par {r.cancelled_by}. Motif : {r.cancellation_reason}</p>:<details><summary>Annuler le reçu</summary><p>Le reçu reste conservé et les sommes sont réintégrées aux soldes dus. Cette action est définitive.</p><Form action="payment-cancel" label="Confirmer l’annulation" hidden={{receipt_id:id}} fields={[{name:'reason',label:'Motif (5 caractères minimum)'}]}/></details>}<p><a href={'/api/exports/recus/'+id}>Télécharger le reçu PDF</a></p><p>QR de référence interne. <Link href="/verification">Vérifier le document dans SCOLIA</Link>.</p></section></main></div>;
}
