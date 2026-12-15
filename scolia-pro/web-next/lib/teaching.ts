import {tx} from './db';
import {periodLocked} from './deliberations';
import type {Account} from './auth';
import {cashToday} from './cash';
export const teachingActions=['jury-standard','staff-create','staff-link','period-create','course-create','course-assign','course-unassign','course-archive'];
export const teachingAdmins=['admin','secretary'];
const txt=(x:unknown,max=160)=>typeof x==='string'&&x.length<=max?x.trim().normalize('NFC'):'';
const uuid=(x:unknown)=>typeof x==='string'&&/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(x);
const date=(x:string)=>/^\d{4}-\d{2}-\d{2}$/.test(x)&&!isNaN(Date.parse(x))&&new Date(x+'T00:00:00Z').toISOString().slice(0,10)===x;
const name=(x:string)=>/^[\p{L}\p{M}][\p{L}\p{M} '\u2019-]*$/u.test(x);
const num=(x:unknown,min:number,max:number)=>typeof x==='string'&&/^\d{1,8}(\.\d{1,2})?$/.test(x)&&Number(x)>=min&&Number(x)<=max;
class TeachingError extends Error{constructor(message:string,public status=400){super(message);}}
const fail=(message:string,status=400):never=>{throw new TeachingError(message,status);};
export async function teachingAction(action:string,b:Record<string,unknown>,a:Account):Promise<{status:number;error?:string}>{
 if(!teachingAdmins.includes(a.role))return {status:403,error:'Accès refusé.'};
 try{return await tx(async c=>{
  const i=a.institution_id,today=cashToday();
  const {rows:[school]}=await c.query('SELECT kind FROM institutions WHERE id=$1 FOR UPDATE',[i]);
  const audit=async(id:string)=>{await c.query('INSERT INTO audit_events(institution_id,actor_id,action,subject_id) VALUES($1,$2,$3,$4)',[i,a.id,action,id]);};
  if(action==='staff-create'){
   const nom=txt(b.nom,120).toUpperCase(),postnom=txt(b.postnom,120).toUpperCase(),prenom=txt(b.prenom,120),gender=txt(b.gender,1),fn=txt(b.function),phone=txt(b.phone,10),hire=txt(b.hire_date,10);
   if(![nom,postnom,prenom].every(name)||!['F','M'].includes(gender)||!fn||!date(hire)||hire>today||(phone&&!/^\d{10}$/.test(phone)))fail('Identité ou date d’engagement invalide.');
   const {rows:[r]}=await c.query('INSERT INTO staff_members(institution_id,nom,postnom,prenom,gender,function,phone,hire_date) VALUES($1,$2,$3,$4,$5,$6,$7,$8) RETURNING id',[i,nom,postnom,prenom,gender,fn,phone||null,hire]);await audit(r.id);return {status:200};
  }
  if(action==='staff-link'){
   if(a.role!=='admin')fail('Liaison réservée à l’administrateur.',403);
   if(!uuid(b.staff_id)||!uuid(b.account_id))fail('Fiche et compte requis.');
   const {rows:[u]}=await c.query("SELECT id FROM accounts WHERE institution_id=$1 AND id=$2 AND active",[i,b.account_id]);
   if(!u)fail('Compte actif introuvable.',404);
   const {rows:[r]}=await c.query('SELECT id,account_id FROM staff_members WHERE institution_id=$1 AND id=$2 AND active',[i,b.staff_id]);
   if(!r)fail('Fiche du personnel introuvable.',404);
   if(r.account_id&&r.account_id!==u.id)fail('La fiche est déjà liée à un autre compte.',409);
   await c.query('UPDATE staff_members SET account_id=$1 WHERE institution_id=$2 AND id=$3',[u.id,i,r.id]);await audit(r.id);return {status:200};
  }
  if(!['ITM','IEM'].includes(school.kind))fail('Moteur pédagogique réservé aux ITM/IEM dans cette phase.',409);
  const {rows:[y]}=await c.query('SELECT id,start_date::text,end_date::text FROM academic_years WHERE institution_id=$1 AND is_current AND NOT closed',[i]);
  if(!y)fail('Sélectionnez une année ouverte.',409);
  if(action==='period-create'){
   const code=txt(b.code,8),label=txt(b.name,120),start=txt(b.start_date,10),end=txt(b.end_date,10);
   if(!['S1','S2','JURY'].includes(code)||!label||!date(start)||!date(end)||start>end||start<y.start_date||end>y.end_date)fail('Période invalide ou hors année scolaire.');
   if(code!=='JURY'&&(await c.query("SELECT id FROM teaching_periods WHERE institution_id=$1 AND year_id=$2 AND code<>'JURY' AND start_date<=$3::date AND end_date>=$4::date",[i,y.id,end,start])).rowCount)fail('Les semestres ne peuvent pas se chevaucher.',409);
   const {rows:[r]}=await c.query('INSERT INTO teaching_periods(institution_id,year_id,code,name,start_date,end_date) VALUES($1,$2,$3,$4,$5,$6) RETURNING id',[i,y.id,code,label,start,end]);await audit(r.id);return {status:200};
  }
  if(action==='jury-standard'){
   if(!uuid(b.promotion_id))fail('Promotion invalide.');
   const {rows:[p]}=await c.query('SELECT id FROM promotions WHERE institution_id=$1 AND year_id=$2 AND id=$3 AND active',[i,y.id,b.promotion_id]);
   if(!p)fail('Promotion introuvable.',404);
   if(await periodLocked(c,i,p.id,'JuryEpreuve'))fail('Jury annuel clôturé.',409);
   // Native DeliberationEngine.StandardJuryEvaluations; only provision on explicit request.
   const standards=[['Stage',150,15,'JuryEpreuve'],["Situation d'intégration",50,5,'JuryEpreuve'],["Dossier d'évaluation",90,9,'JuryEpreuve'],["Épreuve d'intégration",225,22.5,'JuryEpreuve'],['Bloc prévention',60,6,'JuryBloc'],['Bloc diagnostic',50,5,'JuryBloc'],['Bloc gestion',50,5,'JuryBloc']] as const;
   const {rows:existing}=await c.query('SELECT number,name,semester,active FROM courses WHERE institution_id=$1 AND year_id=$2 AND promotion_id=$3',[i,y.id,p.id]);
   let next=Math.max(0,...existing.map(r=>r.number));let added=0;
   for(const [name,max,coef,semester] of standards){
    const matches=existing.filter(r=>r.name.trim().toLowerCase()===name.toLowerCase());
    if(matches.some(r=>r.semester===semester&&r.active))continue;
    if(matches.length)fail('Une épreuve existante doit être vérifiée : '+name,409);
    if(++next>9999)fail('Numérotation des cours épuisée.',409);
    await c.query('INSERT INTO courses(institution_id,year_id,promotion_id,number,name,semester,hours,coefficient,max_score) VALUES($1,$2,$3,$4,$5,$6,1,$7,$8)',[i,y.id,p.id,next,name,semester,coef,max]);added++;
   }
   if(added)await audit(p.id);return {status:200};
  }
  if(action==='course-create'){
   const title=txt(b.name),semester=txt(b.semester,20);
   if(!uuid(b.promotion_id)||!title||!['S1','S2','Annuel','JuryEpreuve','JuryBloc'].includes(semester)||!/^\d{1,4}$/.test(txt(b.number,4))||!num(b.number,1,9999)||!num(b.hours,0.01,1000000)||!num(b.coefficient,0.01,100)||!num(b.max_score,1,2000))fail('Numéro, volume horaire, coefficient ou maxima invalide.');
   if(!(await c.query('SELECT id FROM promotions WHERE institution_id=$1 AND year_id=$2 AND id=$3 AND active',[i,y.id,b.promotion_id])).rowCount)fail('Promotion active introuvable.',404);
   if(await periodLocked(c,i,String(b.promotion_id),semester))fail('Délibération clôturée : cours figés.',409);
   const {rows:[r]}=await c.query('INSERT INTO courses(institution_id,year_id,promotion_id,number,name,semester,hours,coefficient,max_score) VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9) RETURNING id',[i,y.id,b.promotion_id,b.number,title,semester,b.hours,b.coefficient,b.max_score]);await audit(r.id);return {status:200};
  }
  if(!uuid(b.course_id))fail('Cours invalide.');
  const {rows:[course]}=await c.query('SELECT id,active,promotion_id,semester FROM courses WHERE institution_id=$1 AND year_id=$2 AND id=$3',[i,y.id,b.course_id]);
  if(!course)fail('Cours introuvable.',404);
  const {rows:[current]}=await c.query('SELECT id,staff_id FROM course_assignments WHERE institution_id=$1 AND course_id=$2 AND ended_on IS NULL',[i,course.id]);
  if(action==='course-assign'){
   if(['JuryEpreuve','JuryBloc'].includes(course.semester))fail('Épreuve réservée au jury, sans attribution enseignant.',409);
   if(!course.active||!uuid(b.staff_id))fail('Cours ou enseignant invalide.');
   const {rows:[teacher]}=await c.query('SELECT id FROM staff_members WHERE institution_id=$1 AND id=$2 AND active AND hire_date<=$3::date AND (exit_date IS NULL OR exit_date>=$4::date)',[i,b.staff_id,y.end_date,y.start_date]);
   if(!teacher)fail('Enseignant disponible introuvable.',404);
   if(current?.staff_id===teacher.id)return {status:200};
   if(current&&b.confirm_replace!=='yes')fail('Confirmez la réattribution.',409);
   if(current)await c.query("UPDATE course_assignments SET ended_on=$1,end_reason='Réattribué' WHERE institution_id=$2 AND id=$3",[today,i,current.id]);
   await c.query('INSERT INTO course_assignments(institution_id,course_id,staff_id,started_on,assigned_by) VALUES($1,$2,$3,$4,$5)',[i,course.id,teacher.id,today,a.id]);await audit(course.id);return {status:200};
  }
  if(action==='course-unassign'){
   const reason=txt(b.reason,500);if(!current||!reason)fail('Attribution active et motif requis.');
   await c.query('UPDATE course_assignments SET ended_on=$1,end_reason=$2 WHERE institution_id=$3 AND id=$4',[today,reason,i,current.id]);await audit(course.id);return {status:200};
  }
  if(action==='course-archive'){
   if(await periodLocked(c,i,course.promotion_id,course.semester))fail('Délibération clôturée : cours figés.',409);
   if(current)fail('Retirez d’abord l’attribution active.',409);
   if(!['archive','restore'].includes(String(b.mode)))fail('Mode invalide.');
   await c.query('UPDATE courses SET active=$1 WHERE institution_id=$2 AND id=$3',[b.mode==='restore',i,course.id]);await audit(course.id);return {status:200};
  }
  return fail('Action inconnue.',404);
 });}catch(e){if(e instanceof TeachingError)return {status:e.status,error:e.message};if((e as {code?:string}).code==='23505')return {status:409,error:'Numéro, intitulé, période ou liaison déjà utilisé.'};throw e;}
}
