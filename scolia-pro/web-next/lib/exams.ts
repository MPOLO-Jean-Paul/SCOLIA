import {randomBytes} from 'node:crypto';
import {tx} from './db';
import type {Account} from './auth';
import {validDay} from './staff-attendance';
export const examActions=['exam-session','exam-issue','exam-revoke'];
const uuid=(v:unknown)=>typeof v==='string'&&/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(v);
const text=(v:unknown,max:number)=>typeof v==='string'&&v.length<=max?v.trim():'';
export async function examAction(action:string,b:Record<string,unknown>,a:Account):Promise<{status:number;error?:string}>{
 if(!['admin','secretary'].includes(a.role))return {status:403,error:'Accès refusé.'};
 if(action==='exam-revoke'&&a.role!=='admin')return {status:403,error:'Annulation réservée à l’administrateur.'};
 return tx(async c=>{
 const i=a.institution_id;await c.query('SELECT id FROM institutions WHERE id=$1 FOR UPDATE',[i]);
 const audit=async(id:string)=>{await c.query('INSERT INTO audit_events(institution_id,actor_id,action,subject_id) VALUES($1,$2,$3,$4)',[i,a.id,action,id]);};
 if(action==='exam-session'){
  const title=text(b.title,80);
  if(title.length<3||!validDay(b.starts_on)||!validDay(b.ends_on)||b.ends_on<b.starts_on)return {status:400,error:'Session ou dates invalides.'};
  const {rows:[year]}=await c.query('SELECT id,start_date::text,end_date::text FROM academic_years WHERE institution_id=$1 AND is_current AND NOT closed',[i]);
  if(!year||b.starts_on<year.start_date||b.ends_on>year.end_date)return {status:409,error:'Dates hors année scolaire ouverte.'};
  const {rows:[r]}=await c.query('INSERT INTO exam_sessions(institution_id,year_id,title,starts_on,ends_on,created_by) VALUES($1,$2,$3,$4,$5,$6) ON CONFLICT(institution_id,year_id,title) DO NOTHING RETURNING id',[i,year.id,title,b.starts_on,b.ends_on,a.id]);
  if(!r)return {status:409,error:'Session déjà existante.'};await audit(r.id);return {status:200};
 }
 if(action==='exam-revoke'){
  const reason=text(b.reason,500);if(!uuid(b.id)||reason.length<5)return {status:400,error:'Motif obligatoire.'};
  const {rows:[r]}=await c.query('SELECT id,revoked_at FROM exam_cards WHERE institution_id=$1 AND id=$2',[i,b.id]);if(!r)return {status:404,error:'Carte introuvable.'};
  if(r.revoked_at)return {status:409,error:'Carte déjà annulée.'};
  await c.query('UPDATE exam_cards SET revoked_at=clock_timestamp(),revoked_by=$1,revoke_reason=$2 WHERE institution_id=$3 AND id=$4',[a.id,reason,i,r.id]);await audit(r.id);return {status:200};
 }
 if(action!=='exam-issue'||!uuid(b.session_id)||!uuid(b.enrollment_id)||b.confirm!=='yes')return {status:400,error:'Confirmez l’autorisation individuelle de participer à la session.'};
 const {rows:[e]}=await c.query(`SELECT e.id,e.anonymous_code,l.nom,l.postnom,l.prenom,p.code AS promotion,y.label AS year,s.title,s.starts_on::text,s.ends_on::text
 FROM exam_sessions s JOIN academic_years y ON y.institution_id=s.institution_id AND y.id=s.year_id AND NOT y.closed AND y.is_current
 JOIN enrollments e ON e.institution_id=s.institution_id AND e.year_id=s.year_id AND e.status='Actif'
 JOIN learners l ON l.institution_id=e.institution_id AND l.id=e.learner_id
 JOIN promotions p ON p.institution_id=e.institution_id AND p.id=e.promotion_id AND p.active
 WHERE s.institution_id=$1 AND s.id=$2 AND e.id=$3`,[i,b.session_id,b.enrollment_id]);
 if(!e)return {status:404,error:'Session ou inscription active introuvable.'};
 if(!e.anonymous_code)return {status:409,error:'Attribuez d’abord le code anonyme.'};
 const snapshot={institution:a.institution_name,year:e.year,session:e.title,starts_on:e.starts_on,ends_on:e.ends_on,promotion:e.promotion,nom:e.nom,postnom:e.postnom,prenom:e.prenom,anonymous_code:e.anonymous_code};
 const {rows:[r]}=await c.query('INSERT INTO exam_cards(institution_id,session_id,enrollment_id,code,snapshot,issued_by) VALUES($1,$2,$3,$4,$5,$6) ON CONFLICT(institution_id,session_id,enrollment_id) DO NOTHING RETURNING id',[i,b.session_id,e.id,randomBytes(16).toString('hex').toUpperCase(),JSON.stringify(snapshot),a.id]);
 if(!r)return {status:409,error:'Carte déjà émise (une carte annulée ne peut être réactivée).'};await audit(r.id);return {status:200};
 });
}
