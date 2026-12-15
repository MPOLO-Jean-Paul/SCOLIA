import {tx} from './db';
import type {Account} from './auth';
export const attendanceActions=['attendance-day','attendance-mark','discipline-create','discipline-cancel','discipline-reception'];
const uuid=(v:unknown)=>typeof v==='string'&&/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(v);
const text=(v:unknown,max:number)=>typeof v==='string'&&v.length<=max?v.trim():'';
const date=(v:unknown):v is string=>typeof v==='string'&&/^\d{4}-\d{2}-\d{2}$/.test(v)&&!Number.isNaN(Date.parse(v))&&new Date(v).toISOString().slice(0,10)===v;
const appointment=(v:unknown):v is string=>typeof v==='string'&&/^\d{4}-\d{2}-\d{2}T(?:[01]\d|2[0-3]):[0-5]\d$/.test(v)&&date(v.slice(0,10));
export async function attendanceAction(action:string,b:Record<string,unknown>,a:Account):Promise<{status:number;error?:string}>{
 if(!['admin','secretary'].includes(a.role))return {status:403,error:'Accès refusé.'};
 return tx(async c=>{
 const i=a.institution_id;
 await c.query('SELECT id FROM institutions WHERE id=$1 FOR UPDATE',[i]);
 const {rows:[clock]}=await c.query("SELECT (now() AT TIME ZONE 'Africa/Lubumbashi')::date::text AS today");
 const today=clock.today as string;
 const {rows:[y]}=await c.query('SELECT id,start_date::text,end_date::text FROM academic_years WHERE institution_id=$1 AND is_current AND NOT closed',[i]);
 if(!y)return {status:409,error:'Année scolaire ouverte requise.'};
 const audit=async(subject:string)=>{await c.query('INSERT INTO audit_events(institution_id,actor_id,action,subject_id) VALUES($1,$2,$3,$4)',[i,a.id,action,subject]);};
 const inYear=(d:unknown):d is string=>date(d)&&d>=y.start_date&&d<=y.end_date;
 const reason=text(b.reason,2000);
 if(action==='attendance-day'){
  if(!uuid(b.promotion_id)||!inYear(b.day)||b.confirm!=='yes')return {status:400,error:'Confirmez une journée de cours dans l’année.'};
  if(!(await c.query('SELECT id FROM promotions WHERE institution_id=$1 AND year_id=$2 AND id=$3 AND active',[i,y.id,b.promotion_id])).rowCount)return {status:404,error:'Promotion introuvable.'};
  const r=await c.query('INSERT INTO attendance_days(institution_id,year_id,promotion_id,day,confirmed_by) VALUES($1,$2,$3,$4,$5) ON CONFLICT DO NOTHING',[i,y.id,b.promotion_id,b.day,a.id]);if(r.rowCount)await audit(String(b.promotion_id)+':'+b.day);return {status:200};
 }
 if(action==='discipline-cancel'||action==='discipline-reception'){
  if(!uuid(b.id)||reason.length<5)return {status:400,error:'Motif ou compte rendu obligatoire.'};
  const {rows:[d]}=await c.query('SELECT d.* FROM discipline_decisions d JOIN enrollments e ON e.institution_id=d.institution_id AND e.id=d.enrollment_id WHERE d.institution_id=$1 AND d.id=$2 AND e.year_id=$3',[i,b.id,y.id]);
  if(!d)return {status:404,error:'Décision introuvable.'};
  if(d.cancelled_at)return {status:409,error:'Décision annulée.'};
  if(action==='discipline-cancel'){
   await c.query('UPDATE discipline_decisions SET cancelled_at=now(),cancelled_by=$1,cancel_reason=$2 WHERE institution_id=$3 AND id=$4',[a.id,reason,i,b.id]);
  }else{
   if(d.measure!=='Convocation'||!['Recu','Absent'].includes(String(b.reception)))return {status:400,error:'Suite de convocation invalide.'};
   if(d.reception)return {status:409,error:'Suite déjà enregistrée.'};
   if(b.reception==='Absent'&&(await c.query("SELECT id FROM discipline_decisions WHERE institution_id=$1 AND id=$2 AND appointment_at>now() AT TIME ZONE 'Africa/Lubumbashi'",[i,b.id])).rowCount)return {status:409,error:'Le rendez-vous n’est pas encore passé.'};
   await c.query('UPDATE discipline_decisions SET reception=$1,reception_note=$2,reception_at=now(),reception_by=$3 WHERE institution_id=$4 AND id=$5',[b.reception,reason,a.id,i,b.id]);
  }
  await audit(String(b.id));return {status:200};
 }
 if(!uuid(b.enrollment_id))return {status:400,error:'Inscription invalide.'};
 const {rows:[e]}=await c.query("SELECT e.id,e.promotion_id,e.enrolled_on::text,l.guardian_name,l.guardian_phone FROM enrollments e JOIN learners l ON l.institution_id=e.institution_id AND l.id=e.learner_id WHERE e.institution_id=$1 AND e.id=$2 AND e.year_id=$3 AND e.status='Actif'",[i,b.enrollment_id,y.id]);
 if(!e)return {status:404,error:'Inscription active introuvable.'};
 if(action==='attendance-mark'){
  if(!inYear(b.day)||b.day>today||b.day<e.enrolled_on||!['Present','Retard','Absent','Justifie'].includes(String(b.status))||(b.status==='Justifie'&&reason.length<5))return {status:400,error:'Date, statut ou justification invalide.'};
  const {rows:[day]}=await c.query('SELECT status,recorded_status FROM learner_attendance_status WHERE institution_id=$1 AND promotion_id=$2 AND enrollment_id=$3 AND day=$4',[i,e.promotion_id,e.id,b.day]);
  if(!day)return {status:409,error:'Jour de cours non confirmé.'};
  if(day.status==='Exclu')return {status:409,error:'Apprenant exclu ce jour : aucune cotation de présence.'};
  if(day.recorded_status&&b.confirm_replace!=='yes')return {status:409,error:'Confirmez la correction de l’appel.'};
  await c.query('INSERT INTO attendance_marks(institution_id,promotion_id,day,enrollment_id,status,reason,recorded_by) VALUES($1,$2,$3,$4,$5,$6,$7) ON CONFLICT(institution_id,promotion_id,day,enrollment_id) DO UPDATE SET status=excluded.status,reason=excluded.reason,recorded_by=excluded.recorded_by,updated_at=now()',[i,e.promotion_id,b.day,e.id,b.status,reason||null,a.id]);
  await audit(e.id+':'+b.day+':'+(day.recorded_status??'absent')+'→'+b.status);return {status:200};
 }
 if(action!=='discipline-create')return {status:404,error:'Action inconnue.'};
 const requested=String(b.measure),decision=b.decision_date;
 if(!['RenvoiTemporaire','RenvoiDefinitif','Convocation'].includes(requested)||!inYear(decision)||decision>today||decision<e.enrolled_on||reason.length<5)return {status:400,error:'Mesure, date ou motif invalide.'};
 let measure=requested,first:string|null=null,last:string|null=null,at:string|null=null,automatic=false;
 if(requested==='Convocation'){
  if(!appointment(b.appointment_at)||b.appointment_at.slice(0,10)<decision)return {status:400,error:'Rendez-vous invalide.'};
  at=b.appointment_at;
 }else if(requested==='RenvoiTemporaire'){
  if(!inYear(b.first_day)||!inYear(b.last_day)||b.first_day<decision||b.last_day<b.first_day)return {status:400,error:'Période de renvoi invalide.'};
  first=b.first_day;last=b.last_day;
 }
 const {rows:history}=await c.query("SELECT id,measure,reason,decision_date::text,first_day::text,last_day::text,to_char(appointment_at,'YYYY-MM-DD\"T\"HH24:MI') AS appointment,automatic FROM discipline_decisions WHERE institution_id=$1 AND enrollment_id=$2 AND cancelled_at IS NULL",[i,e.id]);
 if(history.some(h=>h.measure===measure&&h.reason===reason&&h.decision_date===decision&&h.first_day===first&&h.last_day===last&&h.appointment===at))return {status:200};
 if(measure!=='Convocation'){
  if(history.some(h=>h.measure==='RenvoiDefinitif'))return {status:409,error:'Renvoi définitif déjà enregistré.'};
  const effective=first??decision;
  if(history.some(h=>h.measure==='RenvoiTemporaire'&&(h.first_day>effective||first!==null&&last!==null&&first<=h.last_day&&last>=h.first_day)))return {status:409,error:'Renvoi en chevauchement ou antérieur à une décision existante.'};
  if(measure==='RenvoiTemporaire'&&history.some(h=>h.measure==='RenvoiTemporaire')){measure='RenvoiDefinitif';automatic=true;first=null;last=null;}
  if(measure==='RenvoiDefinitif'&&(a.role!=='admin'||b.confirm_definitive!=='yes'))return {status:409,error:'Renvoi définitif : confirmation explicite de l’administrateur requise.'};
 }
 const {rows:[d]}=await c.query('INSERT INTO discipline_decisions(institution_id,enrollment_id,measure,reason,decision_date,first_day,last_day,appointment_at,automatic,parent_name,parent_phone,recorded_by) VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12) RETURNING id',[i,e.id,measure,reason,decision,first,last,at,automatic,e.guardian_name,e.guardian_phone,a.id]);
 await audit(d.id);return {status:200};
 });
}
