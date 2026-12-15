import Link from 'next/link';
import {redirect,notFound} from 'next/navigation';
import {currentAccount} from '../../lib/auth';
import {db,tx} from '../../lib/db';
import {staffDays,validDay} from '../../lib/staff-attendance';
import {Form} from '../forms';
import {GeofenceSetup,MobileCheckin} from './geolocation';
export const dynamic='force-dynamic';
const labels:Record<string,string>={Present:'Présent',Retard:'Présent en retard',Absent:'Absent',Justifie:'Absence justifiée',EnAttente:'En attente',SansObjet:'—'};
export default async function Personnel({searchParams}:{searchParams:Promise<{staff?:string;from?:string;to?:string}>}){
 const a=await currentAccount();if(!a)redirect('/');
 const manager=['admin','secretary'].includes(a.role),i=a.institution_id,q=await searchParams;
 const {rows:[clock]}=await db().query("SELECT (now() AT TIME ZONE 'Africa/Lubumbashi')::date::text AS today,date_trunc('month',now() AT TIME ZONE 'Africa/Lubumbashi')::date::text AS month");
 const today=clock.today as string;
 const {rows:members}=await db().query("SELECT id,concat_ws(' ',nom,postnom,prenom) AS name,function,active,hire_date::text,exit_date::text,account_id FROM staff_members WHERE institution_id=$1 AND ($2::boolean OR account_id=$3) ORDER BY nom,postnom,prenom",[i,manager,a.id]);
 const selected=members.find(m=>m.id===q.staff)??(!manager?members[0]:undefined);
 const from=validDay(q.from)?q.from:clock.month,to=validDay(q.to)?q.to:today;
 const rangeOk=from<=to&&Date.parse(to)-Date.parse(from)<=365*86400000;
 const data=selected&&rangeOk?await tx(async c=>{
  const rows=await staffDays(c,i,selected.id,from,to);
  const day=(await staffDays(c,i,selected.id,today,today))[0];
  const {rows:history}=await c.query('SELECT id,day::text,reason,cancel_reason,cancelled_at FROM staff_day_justifications WHERE institution_id=$1 AND staff_id=$2 AND day BETWEEN $3 AND $4 ORDER BY day DESC,recorded_at DESC',[i,selected.id,from,to]);
  return {rows,day,history};
 }):null;
 const {rows:[geo]}=await db().query('SELECT radius_m,revision FROM staff_geofences WHERE institution_id=$1',[i]);
 const teachers=a.role==='admin'?(await db().query("SELECT id,name FROM accounts WHERE institution_id=$1 AND active ORDER BY name",[i])).rows:[];
 return <div className="workspace"><main><Link href="/">Accueil</Link><h1>Personnel et pointage</h1><p>Pointage personnel géolocalisé. Heure de référence : Lubumbashi. Entrée après 08:00:00 = retard. Trois retards sur des journées terminées d’une même semaine = une absence équivalente. Aucune retenue salariale automatique dans cette version.</p>
 {a.role==='admin'&&<GeofenceSetup configured={!!geo} radius={geo?.radius_m??50} revision={geo?.revision??0}/>}
 {manager&&<details><summary>Ajouter un membre du personnel</summary><Form action="staff-create" label="Créer la fiche" fields={[{name:'nom',label:'Nom'},{name:'postnom',label:'Postnom'},{name:'prenom',label:'Prénom'},{name:'gender',label:'Sexe',options:[['F','F'],['M','M']]},{name:'function',label:'Fonction'},{name:'phone',label:'Téléphone (facultatif)',optional:true},{name:'hire_date',label:'Date d’engagement',type:'date',initial:today}]}/></details>}
 <form method="get"><label>Membre<select name="staff" defaultValue={selected?.id??''}><option value="">Choisir</option>{members.map(m=><option key={m.id} value={m.id}>{m.name} — {m.function}</option>)}</select></label><label>Du<input type="date" name="from" defaultValue={from}/></label><label>Au<input type="date" name="to" defaultValue={to}/></label><button>Afficher</button></form>{!rangeOk&&<p>Choisissez une période valide de 366 jours maximum.</p>}
 {selected&&data&&<><h2>{selected.name}</h2>{a.role==='admin'&&!selected.account_id&&teachers.length>0&&<Form action="staff-link" label="Lier le compte personnel" hidden={{staff_id:selected.id}} fields={[{name:'account_id',label:'Compte',options:teachers.map(t=>[t.id,t.name])}]}/>}<section><h3>Pointage du jour — {today}</h3><p>{data.day?.declared_absent?'Absent déclaré':data.day?.verified_entry?'Présent déclaré à '+data.day.entry:data.day?.entry?'Ancienne signature à '+data.day.entry:'Non déclaré'}</p>{selected.account_id===a.id&&selected.active&&selected.hire_date<=today&&(!selected.exit_date||selected.exit_date>=today)&&!data.day?.entry&&!data.day?.declared_absent&&<MobileCheckin key={selected.id} staffId={selected.id} configured={!!geo} radius={geo?.radius_m??50}/>}</section>
 <section><h3>Bilan de la période</h3><p>Présences : {data.rows.filter(r=>r.status==='Present').length} · Retards : {data.rows.filter(r=>r.status==='Retard').length} · Absences : {data.rows.filter(r=>r.status==='Absent').length} · Justifiées : {data.rows.filter(r=>r.status==='Justifie').length} · Conversions : {data.rows.filter(r=>r.conversion).length} · Jours potentiellement déductibles : {data.rows.filter(r=>r.deductible).length}.</p><div className="table-scroll"><table><thead><tr><th>Date</th><th>Entrée</th><th>Sortie</th><th>Statut</th><th>Conversion</th><th>Justification</th></tr></thead><tbody>{data.rows.map(r=><tr key={r.day}><td>{r.day}</td><td>{r.entry??'—'}</td><td>{r.exit??'—'}</td><td>{labels[r.status]}</td><td>{r.conversion?'1 absence équivalente':'—'}</td><td>{r.reason??'—'}{manager&&r.day<=today&&r.day>=selected.hire_date&&(!selected.exit_date||r.day<=selected.exit_date)&&!r.justification_id&&<details><summary>Justifier</summary><Form action="staff-justify" label="Enregistrer" hidden={{staff_id:selected.id,day:r.day}} fields={[{name:'reason',label:'Motif'}]}/></details>}</td></tr>)}</tbody></table></div></section>
 <section><h3>Historique des justifications</h3>{data.history.map(j=><div key={j.id}><p>{j.day} — {j.reason}{j.cancelled_at?' · Annulée : '+j.cancel_reason:''}</p>{manager&&!j.cancelled_at&&<Form action="staff-justify-cancel" label="Annuler la justification" hidden={{id:j.id}} fields={[{name:'reason',label:'Motif d’annulation'}]}/>}</div>)}</section></>}</main></div>;
}
