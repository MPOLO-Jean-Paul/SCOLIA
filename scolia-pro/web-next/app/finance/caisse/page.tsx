import Link from 'next/link';
import {redirect,notFound} from 'next/navigation';
import {currentAccount} from '../../../lib/auth';
import {cashRoles,cashSituation,cashToday} from '../../../lib/cash';
import {db,tx} from '../../../lib/db';
import {Form} from '../../forms';
import {ExpenseForm} from './expense-form';
export const dynamic='force-dynamic';
export default async function CashPage(){
 const a=await currentAccount();if(!a)redirect('/');if(!cashRoles.includes(a.role))notFound();
 const i=a.institution_id,today=cashToday();
 const [q,school,ops,closings]=await Promise.all([
 tx(c=>cashSituation(c,i,today)),
 db().query('SELECT currency_symbol FROM institutions WHERE id=$1',[i]),
 db().query("SELECT id,number,expense_date::text AS date,category,beneficiary,amount,method,status,cancellation_reason FROM expenses WHERE institution_id=$1 ORDER BY expense_date DESC,created_at DESC LIMIT 100",[i]),
 db().query('SELECT id,closing_date::text AS date,opening,cash_in,cash_out,expected,counted,difference,note FROM cash_closings WHERE institution_id=$1 ORDER BY closing_date DESC LIMIT 100',[i])
 ]);
 const symbol=school.rows[0].currency_symbol,last=closings.rows[0];
 const {rows:movements}=await db().query(`WITH last AS (SELECT closing_date,created_at FROM cash_closings WHERE institution_id=$1 ORDER BY closing_date DESC LIMIT 1),
 ops AS (SELECT id,number,payment_date AS day,created_at,amount,method,'Recette' AS nature,snapshot->>'learner' AS label FROM receipts WHERE institution_id=$1 AND status='Valide' UNION ALL SELECT id,number,expense_date,created_at,amount,method,'Dépense',category||' · '||beneficiary FROM expenses WHERE institution_id=$1 AND status='Valide')
 SELECT o.id,o.number,o.day::text,o.amount,o.method,o.nature,o.label FROM ops o LEFT JOIN last l ON true WHERE o.day<=$2::date AND (l.closing_date IS NULL OR o.day>l.closing_date OR (o.day=l.closing_date AND o.created_at>l.created_at)) ORDER BY o.day DESC,o.created_at DESC LIMIT 100`,[i,today]);
 return <div className="workspace"><main><Link href="/finance">Retour aux encaissements</Link><h1>Caisse et dépenses</h1><p>Prototype de test — les espèces sont distinctes des moyens non monétaires en espèces. Aucun fonds réel.</p><section><h2>Situation au {today}</h2><p>Ouverture : {q.opening} {symbol} · Recettes espèces : {q.cash_in} {symbol} · Dépenses espèces : {q.cash_out} {symbol}</p><h3>Espèces attendues : {q.expected} {symbol}</h3><p>Recettes hors espèces : {q.non_cash_in} {symbol}</p><p>Dernier arrêté : {last?.date??'Aucun'}</p></section><section><h2>Journal courant (100 derniers mouvements)</h2><div className="table-scroll"><table><thead><tr><th>Date</th><th>Numéro</th><th>Nature</th><th>Libellé</th><th>Mode</th><th>Montant</th></tr></thead><tbody>{movements.map(m=><tr key={m.id}><td>{m.day}</td><td>{m.nature==='Recette'?<Link href={'/finance/recus/'+m.id}>{m.number}</Link>:m.number}</td><td>{m.nature}</td><td>{m.label}</td><td>{m.method}</td><td>{m.amount} {symbol}</td></tr>)}</tbody></table></div></section><section><h2>Dépenses</h2><ExpenseForm today={today}/><div className="table-scroll"><table><thead><tr><th>Numéro</th><th>Date</th><th>Catégorie</th><th>Bénéficiaire</th><th>Montant</th><th>Statut</th></tr></thead><tbody>{ops.rows.map(e=><tr key={e.id}><td>{e.number}</td><td>{e.date}</td><td>{e.category}</td><td>{e.beneficiary}</td><td>{e.amount} {symbol}</td><td>{e.status==='Annule'?'Annulé : '+e.cancellation_reason:<details><summary>Valide — annuler</summary><Form action="expense-cancel" label="Confirmer l’annulation" hidden={{id:e.id}} fields={[{name:'reason',label:'Motif (5 caractères minimum)'}]}/></details>}</td></tr>)}</tbody></table></div></section><section><h2>Arrêté de caisse</h2><p>Un arrêté est définitif. Un écart doit être justifié. Les opérations suivantes du même jour entrent dans la prochaine période.</p><Form action="cash-close" label="Confirmer l’arrêté" fields={[{name:'date',label:'Date de l’arrêté',type:'date',initial:today},{name:'amount',label:'Espèces réellement comptées'},{name:'note',label:'Explication de l’écart',optional:true}]}/><div className="table-scroll"><table><thead><tr><th>Date</th><th>Ouverture</th><th>Recettes</th><th>Dépenses</th><th>Attendu</th><th>Compté</th><th>Écart</th><th>Motif</th></tr></thead><tbody>{closings.rows.map(c=><tr key={c.id}><td>{c.date}</td><td>{c.opening}</td><td>{c.cash_in}</td><td>{c.cash_out}</td><td>{c.expected}</td><td>{c.counted}</td><td>{c.difference}</td><td>{c.note??'—'}</td></tr>)}</tbody></table></div></section></main></div>;
}
