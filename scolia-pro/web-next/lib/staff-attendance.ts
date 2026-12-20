import {tx} from './db';
import type {Account} from './auth';
import type {PoolClient} from 'pg';
import {configureGeofence,verifyGeofence} from './geofence';
export const staffAttendanceActions=['staff-sign','staff-justify','staff-justify-cancel','staff-location-check','staff-geofence-configure'];
const uuid=(x:unknown)=>typeof x==='string'&&/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(x);
export const validDay=(x:unknown):x is string=>typeof x==='string'&&/^\d{4}-\d{2}-\d{2}$/.test(x)&&!Number.isNaN(Date.parse(x))&&new Date(x).toISOString().slice(0,10)===x;
const text=(x:unknown,max:number)=>typeof x==='string'&&x.length<=max?x.trim():'';
export async function staffDays(c:PoolClient,i:string,staff:string,from:string,to:string){
 // Extend the calculation to whole weeks, then filter the displayed dates.
 // A conversion is assigned to the third completed late day, not to the range boundary.
 const {rows}=await c.query(`WITH member AS (
 SELECT * FROM staff_members WHERE institution_id=$1 AND id=$2
 ), dates AS (
 SELECT d::date AS day,(now() AT TIME ZONE 'Africa/Lubumbashi')::date AS today
 FROM generate_series(date_trunc('week',$3::date::timestamp),date_trunc('week',$4::date::timestamp)+interval '6 days',interval '1 day') d
 ), facts AS (
 SELECT d.day,d.today,
 en.signed_at AS entry,ex.signed_at AS exit, en.geo_revision IS NOT NULL AS verified_entry, ab.signed_at AS declared_absent,
 coalesce((en.signed_at AT TIME ZONE 'Africa/Lubumbashi')::time>time '08:00:00',false) AS late,
 j.id AS justification_id,j.reason,
 (m.active AND d.day>=m.hire_date AND (m.exit_date IS NULL OR d.day<=m.exit_date) AND extract(isodow FROM d.day)<6) AS applicable
 FROM dates d CROSS JOIN member m
 LEFT JOIN staff_attendance_marks en ON en.institution_id=m.institution_id AND en.staff_id=m.id AND en.day=d.day AND en.kind='Entree'
 LEFT JOIN staff_attendance_marks ex ON ex.institution_id=m.institution_id AND ex.staff_id=m.id AND ex.day=d.day AND ex.kind='Sortie'
 LEFT JOIN staff_attendance_marks ab ON ab.institution_id=m.institution_id AND ab.staff_id=m.id AND ab.day=d.day AND ab.kind='Absent'
 LEFT JOIN staff_day_justifications j ON j.institution_id=m.institution_id AND j.staff_id=m.id AND j.day=d.day AND j.cancelled_at IS NULL
 ), states AS (
 SELECT *,CASE WHEN declared_absent IS NOT NULL AND day<=today THEN CASE WHEN justification_id IS NOT NULL THEN 'Justifie' ELSE 'Absent' END WHEN entry IS NOT NULL AND (verified_entry OR exit IS NOT NULL) AND day<=today THEN CASE WHEN late THEN 'Retard' ELSE 'Present' END
 WHEN NOT applicable OR day>today THEN 'SansObjet' WHEN day=today THEN 'EnAttente'
 WHEN justification_id IS NOT NULL THEN 'Justifie' ELSE 'Absent' END AS status FROM facts
 ), counted AS (
 SELECT *,sum(CASE WHEN status='Retard' AND day<today THEN 1 ELSE 0 END) OVER(PARTITION BY date_trunc('week',day::timestamp) ORDER BY day ROWS UNBOUNDED PRECEDING) AS late_count FROM states
 ), converted AS (
 SELECT *,status='Retard' AND day<today AND late_count%3=0 AND late_count>0 AS conversion FROM counted
 )
 SELECT day::text,status,to_char(entry AT TIME ZONE 'Africa/Lubumbashi','HH24:MI:SS') AS entry,to_char(exit AT TIME ZONE 'Africa/Lubumbashi','HH24:MI:SS') AS exit,
 late,verified_entry,declared_absent IS NOT NULL AS declared_absent,justification_id,reason,conversion,(status='Absent' OR (conversion AND justification_id IS NULL)) AS deductible
 FROM converted WHERE day BETWEEN $3::date AND $4::date ORDER BY day`,[i,staff,from,to]);return rows;
}
export async function staffAttendanceAction(action:string,b:Record<string,unknown>,a:Account):Promise<{status:number;error?:string}>{
 const manager=['admin','secretary'].includes(a.role);
 const selfAction=['staff-sign','staff-location-check'].includes(action);
 if(!manager&&!selfAction)return {status:403,error:'Accès refusé.'};
 const staff=text(b.staff_id,36),reason=text(b.reason,2000);
 return tx(async c=>{
 const i=a.institution_id;
 const {rows:[institution]}=await c.query('SELECT access_state FROM institutions WHERE id=$1 FOR UPDATE',[i]);
 const {rows:[actor]}=await c.query('SELECT role FROM accounts WHERE institution_id=$1 AND id=$2 AND active FOR SHARE',[i,a.id]);
 if(!actor||actor.role!==a.role||!institution||institution.access_state==='suspended')return {status:401,error:'Connexion requise.'};
 if(institution.access_state==='readonly')return {status:423,error:'Votre établissement est en lecture seule.'};
 const {rows:[clock]}=await c.query("SELECT (now() AT TIME ZONE 'Africa/Lubumbashi')::date::text AS today");
 const today=clock.today as string;
 if(action==='staff-geofence-configure')return configureGeofence(c,i,a,b);
 const audit=async(subject:string)=>{await c.query('INSERT INTO audit_events(institution_id,actor_id,action,subject_id) VALUES($1,$2,$3,$4)',[i,a.id,action,subject]);};
 if(action==='staff-justify-cancel'){
  if(!uuid(b.id)||reason.length<5)return {status:400,error:'Motif obligatoire.'};
  const {rows:[j]}=await c.query('SELECT id,cancelled_at FROM staff_day_justifications WHERE institution_id=$1 AND id=$2',[i,b.id]);
  if(!j)return {status:404,error:'Justification introuvable.'};
  if(j.cancelled_at)return {status:409,error:'Justification déjà annulée.'};
  await c.query('UPDATE staff_day_justifications SET cancelled_at=now(),cancelled_by=$1,cancel_reason=$2 WHERE institution_id=$3 AND id=$4',[a.id,reason,i,j.id]);await audit(j.id);return {status:200};
 }
 if(!uuid(staff))return {status:400,error:'Membre du personnel invalide.'};
 const {rows:[m]}=await c.query('SELECT id,active,hire_date::text,exit_date::text FROM staff_members WHERE institution_id=$1 AND id=$2 AND ($3::boolean OR account_id=$4) FOR SHARE',[i,staff,manager&&!selfAction,a.id]);
 if(!m)return {status:404,error:'Membre du personnel introuvable.'};
 if(selfAction){
  if(!m.active||m.hire_date>today||m.exit_date&&m.exit_date<today)return {status:409,error:'Membre hors activité.'};
  const kind=b.kind==='Present'?'Entree':b.kind==='Absent'?'Absent':null;
  if(action==='staff-sign'&&!kind)return {status:400,error:'Choisissez présent ou absent.'};
  const {rows:marks}=await c.query('SELECT kind FROM staff_attendance_marks WHERE institution_id=$1 AND staff_id=$2 AND day=$3',[i,staff,today]);
  if(marks.length)return {status:409,error:'Pointage déjà enregistré aujourd’hui.'};
  const geo=await verifyGeofence(c,i,b);
  if(!geo.proof)return {status:geo.status,error:geo.error};
  if(action==='staff-location-check')return {status:200};
  const proof=geo.proof;
  const r=await c.query(`WITH stamp AS (SELECT clock_timestamp() AS at)
 INSERT INTO staff_attendance_marks(institution_id,staff_id,day,kind,signed_at,recorded_by,geo_distance_m,geo_accuracy_m,geo_center_accuracy_m,geo_radius_m,geo_revision)
 SELECT $1,$2,$3,$4,at,$5,$6,$7,$8,$9,$10 FROM stamp WHERE (at AT TIME ZONE 'Africa/Lubumbashi')::date=$3::date`,[i,staff,today,kind,a.id,proof.distance,proof.accuracy,proof.centerAccuracy,proof.radius,proof.revision]);
  if(!r.rowCount)return {status:409,error:'La date a changé. Réessayez.'};
  await audit(staff+':'+today+':'+kind+':GPS');return {status:200};
 }
  if(action!=='staff-justify')return {status:404,error:'Action inconnue.'};
 const day=b.day;
 if(!validDay(day)||day>today||day<m.hire_date||m.exit_date&&day>m.exit_date||reason.length<5)return {status:400,error:'Date d’activité et motif de 5 à 2000 caractères requis.'};
 const r=await c.query('INSERT INTO staff_day_justifications(institution_id,staff_id,day,reason,recorded_by) VALUES($1,$2,$3,$4,$5) ON CONFLICT(institution_id,staff_id,day) WHERE cancelled_at IS NULL DO NOTHING RETURNING id',[i,staff,day,reason,a.id]);
 if(!r.rowCount)return {status:409,error:'Journée déjà justifiée.'};
 await audit(r.rows[0].id);return {status:200};
 });
}
