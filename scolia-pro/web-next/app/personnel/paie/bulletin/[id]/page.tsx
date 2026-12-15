import Link from 'next/link';
import {redirect,notFound} from 'next/navigation';
import {currentAccount} from '../../../../../lib/auth';
import {db} from '../../../../../lib/db';
import {PrintButton} from './print-button';
export const dynamic='force-dynamic';
export default async function Bulletin({params}:{params:Promise<{id:string}>}){
 const a=await currentAccount();if(!a)redirect('/');
 const {id}=await params;if(!/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(id))notFound();
 const {rows:[s]}=await db().query("SELECT s.*,to_char(s.month,'YYYY-MM') AS period,p.paid_on::text,p.method,p.reference FROM payroll_slips s JOIN staff_members m ON m.institution_id=s.institution_id AND m.id=s.staff_id LEFT JOIN payroll_payments p ON p.institution_id=s.institution_id AND p.slip_id=s.id WHERE s.institution_id=$1 AND s.id=$2 AND s.status='Valide' AND ($3::boolean OR m.account_id=$4)",[a.institution_id,id,['admin','accountant'].includes(a.role),a.id]);
 if(!s)notFound();
 return <main className="payroll-print"><style>{' .payroll-print{max-width:760px;margin:auto;padding:24px}.payroll-print table{width:100%;border-collapse:collapse}.payroll-print td,.payroll-print th{padding:10px;border-bottom:1px solid #999;text-align:left}.payroll-print td:last-child{text-align:right}@media print{.no-print{display:none!important}body,.payroll-print{background:white!important;color:black!important}.payroll-print{margin:0;max-width:none;padding:0} @page{size:A4;margin:18mm}} '}</style><div className="no-print"><Link href="/personnel/paie">Retour à la paie</Link><PrintButton/></div><header><h2>{a.institution_name}</h2><h1>Bulletin de paie</h1><p>Période : {s.period}</p></header><p>Personnel : <strong>{s.snapshot.name}</strong> — {s.snapshot.function}</p><p>Référence : {s.id}</p><table><thead><tr><th>Rubrique</th><th>Montant ({s.currency_symbol})</th></tr></thead><tbody><tr><td>Salaire de base</td><td>{s.base}</td></tr><tr><td>Primes</td><td>{s.allowances}</td></tr><tr><td>Retenues</td><td>{s.deductions}</td></tr><tr><td>Avances</td><td>{s.advances}</td></tr><tr><th>Net</th><td><strong>{s.net}</strong></td></tr></tbody></table>{s.adjustment_reason&&<p>Justification : {s.adjustment_reason}</p>}<p>État : {s.paid_on?'Soldé le '+s.paid_on+' — '+s.method:'Validé — non soldé'}</p>{s.reference&&<p>Référence du règlement : {s.reference}</p>}<p>Bulletin validé le {new Intl.DateTimeFormat('fr-FR',{dateStyle:'long',timeZone:'Africa/Lubumbashi'}).format(new Date(s.approved_at))}.</p></main>;
}
