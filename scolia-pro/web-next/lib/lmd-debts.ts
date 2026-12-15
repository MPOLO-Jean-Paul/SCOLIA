import {tx} from './db';
import {verifyPassword,digest,type Account} from './auth';
export const debtActions=['lmd-debt-attempt'];
const uuid=(x:unknown)=>typeof x==='string'&&/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(x);
const text=(x:unknown,max:number)=>typeof x==='string'&&x.length<=max?x.trim():'';
export async function debtAction(action:string,b:Record<string,unknown>,a:Account):Promise<{status:number;error?:string}>{
 if(action!=='lmd-debt-attempt')return {status:404,error:'Action inconnue.'};
 if(a.role!=='admin')return {status:403,error:'Validation réservée à l’administrateur.'};
 const id=text(b.debt_id,36),enrollment=text(b.enrollment_id,36),mark=text(b.mark,5),reason=text(b.reason,300),reference=text(b.jury_reference,120);
 if(!uuid(id)||!uuid(enrollment)||!/^\d{1,2}(\.\d{1,2})?$/.test(mark)||Number(mark)>20||reason.length<5||!reference)return {status:400,error:'Note sur 20, inscription, motif et référence du jury obligatoires.'};
 return tx(async c=>{
  const i=a.institution_id;
  await c.query('SELECT id FROM institutions WHERE id=$1 FOR UPDATE',[i]);
  const {rows:[d]}=await c.query(`SELECT d.id,e.learner_id,y.start_date AS origin_start FROM lmd_debts d
   JOIN enrollments e ON e.institution_id=d.institution_id AND e.id=d.enrollment_id
   JOIN academic_years y ON y.institution_id=e.institution_id AND y.id=e.year_id
   JOIN institutions s ON s.id=d.institution_id AND s.kind='ESU'
   JOIN lmd_sessions ls ON ls.institution_id=d.institution_id AND ls.promotion_id=d.promotion_id AND ls.status='Cloturee'
   WHERE d.institution_id=$1 AND d.id=$2`,[i,id]);
  if(!d)return {status:404,error:'Dette introuvable.'};
  const {rows:[en]}=await c.query(`SELECT e.id FROM enrollments e JOIN academic_years y ON y.institution_id=e.institution_id AND y.id=e.year_id
   WHERE e.institution_id=$1 AND e.id=$2 AND e.learner_id=$3 AND e.status='Actif' AND y.is_current AND NOT y.closed AND y.start_date>$4::date`,[i,enrollment,d.learner_id,d.origin_start]);
  if(!en)return {status:409,error:'Une inscription active dans une année ultérieure ouverte est nécessaire.'};
  const {rows:[state]}=await c.query('SELECT coalesce(max(attempt),0)::int AS attempts,coalesce(bool_or(mark>=10),false) AS cleared FROM lmd_debt_attempts WHERE institution_id=$1 AND debt_id=$2',[i,id]);
  if(state.cleared)return {status:409,error:'Dette déjà régularisée. Les crédits ne peuvent pas être capitalisés deux fois.'};
  const password=typeof b.password==='string'&&b.password.length<=128?b.password:'',key=digest('lmd-debt-confirm|'+i+'|'+a.id);
  const {rows:[lim]}=await c.query("INSERT INTO login_limits(key,window_start,attempts) VALUES($1,now(),1) ON CONFLICT(key) DO UPDATE SET attempts=CASE WHEN login_limits.window_start<now()-interval '15 minutes' THEN 1 ELSE login_limits.attempts+1 END,window_start=CASE WHEN login_limits.window_start<now()-interval '15 minutes' THEN now() ELSE login_limits.window_start END RETURNING attempts",[key]);
  if(lim.attempts>5)return {status:429,error:'Réessayez dans 15 minutes.'};
  const {rows:[actor]}=await c.query("SELECT password_hash FROM accounts WHERE institution_id=$1 AND id=$2 AND active AND role='admin'",[i,a.id]);
  if(!actor||!password||!await verifyPassword(password,actor.password_hash))return {status:403,error:'Mot de passe incorrect.'};
  await c.query('DELETE FROM login_limits WHERE key=$1',[key]);
  await c.query('INSERT INTO lmd_debt_attempts(institution_id,debt_id,attempt,current_enrollment_id,mark,reason,jury_reference,recorded_by) VALUES($1,$2,$3,$4,$5,$6,$7,$8)',[i,id,state.attempts+1,enrollment,mark,reason,reference,a.id]);
  await c.query('INSERT INTO audit_events(institution_id,actor_id,action,subject_id) VALUES($1,$2,$3,$4)',[i,a.id,Number(mark)>=10?'lmd-debt-cleared':'lmd-debt-attempt',id+':'+String(state.attempts+1)]);
  return {status:200};
 });
}
