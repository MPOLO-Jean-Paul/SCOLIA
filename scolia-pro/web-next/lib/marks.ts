import {tx} from './db';
import {periodLocked} from './deliberations';
import type {Account} from './auth';
import type {PoolClient} from 'pg';
export const markActions=['mark-save','mark-submit','mark-return'];
const uuid=(v:unknown)=>typeof v==='string'&&/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(v);
export const kindsFor=(semester:string)=>['JuryEpreuve','JuryBloc'].includes(semester)?['Jury']:semester==='Annuel'?['S1','S2','Appui']:semester==='S1'?['S1','Appui']:semester==='S2'?['S2','Appui']:[];
export async function courseAccess(c:PoolClient,a:Account,id:string){
 if(!['admin','secretary','teacher'].includes(a.role)||!uuid(id))return null;
 const {rows:[r]}=await c.query(`SELECT c.*,y.closed,y.is_current,p.code AS promotion_code FROM courses c JOIN academic_years y ON y.institution_id=c.institution_id AND y.id=c.year_id JOIN promotions p ON p.institution_id=c.institution_id AND p.id=c.promotion_id JOIN institutions i ON i.id=c.institution_id WHERE c.institution_id=$1 AND c.id=$2 AND i.kind IN ('ITM','IEM') AND ($3::boolean OR (c.active AND c.semester NOT IN ('JuryEpreuve','JuryBloc') AND EXISTS(SELECT 1 FROM course_assignments ca JOIN staff_members s ON s.institution_id=ca.institution_id AND s.id=ca.staff_id WHERE ca.institution_id=c.institution_id AND ca.course_id=c.id AND ca.ended_on IS NULL AND s.account_id=$4 AND s.active AND s.hire_date<=y.end_date AND (s.exit_date IS NULL OR s.exit_date>=y.start_date))))`,[a.institution_id,id,a.role!=='teacher',a.id]);
 return r??null;
}
export async function markAction(action:string,b:Record<string,unknown>,a:Account):Promise<{status:number;error?:string}>{
 if(!['admin','secretary','teacher'].includes(a.role))return {status:403,error:'Accès refusé.'};
 const id=typeof b.course_id==='string'?b.course_id:'',kind=typeof b.kind==='string'?b.kind:'';
 return tx(async c=>{
  const i=a.institution_id;await c.query('SELECT id FROM institutions WHERE id=$1 FOR UPDATE',[i]);
  const course=await courseAccess(c,a,id);if(!course)return {status:404,error:'Cours inaccessible.'};
  if(course.closed||!course.is_current||!course.active)return {status:409,error:'Cours ou année verrouillés.'};
  if(kind==='Jury'&&a.role==='teacher')return {status:403,error:'Cotation réservée au jury.'};
  if(!kindsFor(course.semester).includes(kind))return {status:400,error:'Nature de cote incompatible.'};
  if(await periodLocked(c,i,course.promotion_id,course.semester,kind))return {status:409,error:'Délibération clôturée : cotes verrouillées.'};
  const {rows:[submitted]}=await c.query('SELECT submitted_at FROM mark_submissions WHERE institution_id=$1 AND course_id=$2 AND kind=$3',[i,id,kind]);
  const audit=async(subject:string,op:string)=>{await c.query('INSERT INTO audit_events(institution_id,actor_id,action,subject_id) VALUES($1,$2,$3,$4)',[i,a.id,op,subject]);};
  if(action==='mark-return'){
   if(a.role==='teacher')return {status:403,error:'Réservé au secrétariat.'};
   const reason=typeof b.reason==='string'?b.reason.trim():'';
   if(reason.length<5||reason.length>500)return {status:400,error:'Motif obligatoire (5 à 500 caractères).'};
   if(!submitted)return {status:409,error:'Feuille non remise.'};
   await c.query('DELETE FROM mark_submissions WHERE institution_id=$1 AND course_id=$2 AND kind=$3',[i,id,kind]);
   await audit(id+':'+kind+':'+reason,'mark.return');return {status:200};
  }
  if(submitted)return {status:409,error:'Feuille remise : demandez son renvoi au secrétariat.'};
  if(action==='mark-submit'){
   const {rows:[n]}=await c.query("SELECT count(*)::int AS total,count(m.value)::int AS graded FROM enrollments e LEFT JOIN course_marks m ON m.institution_id=e.institution_id AND m.enrollment_id=e.id AND m.course_id=$3 AND m.kind=$4 WHERE e.institution_id=$1 AND e.promotion_id=$2 AND e.year_id=$5 AND e.status='Actif'",[i,course.promotion_id,id,kind,course.year_id]);
   if(!n.total||n.graded!==n.total)return {status:409,error:'La feuille doit être complète avant remise.'};
   await c.query('INSERT INTO mark_submissions(institution_id,course_id,kind,submitted_by) VALUES($1,$2,$3,$4)',[i,id,kind,a.id]);await audit(id+':'+kind,'mark.submit');return {status:200};
  }
  if(action!=='mark-save')return {status:404,error:'Action inconnue.'};
  const code=typeof b.code==='string'?b.code.trim().toUpperCase():'',value=typeof b.value==='string'?b.value.trim():null;
  if(!/^[A-Z0-9][A-Z0-9-]{2,14}[A-Z0-9]$/.test(code)||value===null||(value!==''&&(!/^\d{1,4}(\.\d{1,2})?$/.test(value)||Number(value)>(kind==='Appui'?10:Number(course.max_score)))))return {status:400,error:'Code ou cote invalide.'};
  const {rows:[e]}=await c.query("SELECT id FROM enrollments WHERE institution_id=$1 AND promotion_id=$2 AND year_id=$3 AND anonymous_code=$4 AND status='Actif'",[i,course.promotion_id,course.year_id,code]);
  if(!e)return {status:404,error:'Code absent de la promotion.'};
  const {rows:[old]}=await c.query('SELECT value FROM course_marks WHERE institution_id=$1 AND course_id=$2 AND enrollment_id=$3 AND kind=$4',[i,id,e.id,kind]);
  if(a.role==='teacher'&&(old||value===''))return {status:409,error:'La correction d’une cote existante est réservée au secrétariat.'};
  if(value==='')await c.query('DELETE FROM course_marks WHERE institution_id=$1 AND course_id=$2 AND enrollment_id=$3 AND kind=$4',[i,id,e.id,kind]);
  else await c.query('INSERT INTO course_marks(institution_id,course_id,enrollment_id,kind,value,recorded_by) VALUES($1,$2,$3,$4,$5,$6) ON CONFLICT(institution_id,course_id,enrollment_id,kind) DO UPDATE SET value=excluded.value,recorded_by=excluded.recorded_by,updated_at=clock_timestamp()',[i,id,e.id,kind,value,a.id]);
  await audit(id+':'+e.id+':'+kind+':'+(old?.value??'absent')+'→'+(value||'absent'),'mark.save');return {status:200};
 });
}
