import Link from 'next/link';
import {redirect,notFound} from 'next/navigation';
import {currentAccount} from '../../../../lib/auth';
import {financeRoles} from '../../../../lib/finance';
import {db} from '../../../../lib/db';
export const dynamic='force-dynamic';
export default async function Receipt({params}:{params:Promise<{id:string}>}){
 const a=await currentAccount();if(!a)redirect('/');if(!financeRoles.includes(a.role))notFound();
 const {id}=await params;const {rows:[r]}=await db().query('SELECT number,payment_date::text,amount,method,status,snapshot FROM receipts WHERE institution_id=$1 AND id::text=$2',[a.institution_id,id]);if(!r)notFound();
 const s=r.snapshot;
 return <div className="workspace"><main><Link href="/finance">Retour aux encaissements</Link><h1>Reçu {r.number}</h1><section><h2>{s.institution}</h2><p>{r.payment_date} — {r.status}</p><p>{s.learner} · {s.promotion} · {s.year}</p><p>Code anonyme : {s.anonymous_code??'—'}</p><p>Caissier : {s.cashier} · Mode : {r.method}</p><table><thead><tr><th>Rubrique</th><th>Montant</th></tr></thead><tbody>{s.allocations.map((l:{id:string;kind:string;label:string;amount:string})=><tr key={l.kind+l.id}><td>{l.label}</td><td>{l.amount} {s.symbol}</td></tr>)}</tbody></table><h2>Total : {r.amount} {s.symbol}</h2><p>Solde à l’émission : {s.balance_after} {s.symbol}</p><p>Reçu de test — PDF officiel et vérification QR à compléter.</p></section></main></div>;
}
