import {tx} from './db';
import {snapshotIdentities} from './academic-documents';
import {verifyPassword,digest,type Account} from './auth';
import type {PoolClient} from 'pg';
export const lmdActions=['lmd-program','lmd-unit','lmd-element','lmd-validate','lmd-mark','lmd-publish-s1','lmd-close-first','lmd-close-final'];
const uuid=(x:unknown)=>typeof x==='string'&&/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(x);
const text=(x:unknown,max:number)=>typeof x==='string'&&x.length<=max?x.trim():'';
const dec=(x:unknown,max:number)=>typeof x==='string'&&/^\d{1,5}(\.\d{1,2})?$/.test(x)&&Number(x)<=max;
export async function lmdResults(c:PoolClient,i:string,p:string,second=false){
 const {rows}=await c.query(`WITH element_marks AS (
 SELECT enrollment_id,element_id,max(score) AS score FROM lmd_marks WHERE institution_id=$1 AND promotion_id=$2 AND (session=1 OR $3::boolean) GROUP BY enrollment_id,element_id
 ), ues AS (
 SELECT e.id,e.anonymous_code,u.id AS unit_id,u.code,u.name,u.semester,u.credits,pr.compensate_within,pr.compensate_between,
 CASE WHEN count(el.id)>0 AND count(m.score)=count(el.id) THEN round(sum(m.score*el.weight)/sum(el.weight),2) END AS average,
 coalesce(bool_and(m.score>=10) FILTER(WHERE el.id IS NOT NULL),false) AS all_pass
 FROM enrollments e JOIN lmd_programs pr ON pr.institution_id=e.institution_id AND pr.promotion_id=e.promotion_id AND pr.validated_at IS NOT NULL
 JOIN lmd_units u ON u.institution_id=pr.institution_id AND u.promotion_id=pr.promotion_id
 LEFT JOIN lmd_elements el ON el.institution_id=u.institution_id AND el.promotion_id=u.promotion_id AND el.unit_id=u.id
 LEFT JOIN element_marks m ON m.enrollment_id=e.id AND m.element_id=el.id
 WHERE e.institution_id=$1 AND e.promotion_id=$2 AND e.status='Actif'
 GROUP BY e.id,e.anonymous_code,u.id,u.code,u.name,u.semester,u.credits,pr.compensate_within,pr.compensate_between
 ), terms AS (
 SELECT *,CASE WHEN count(average) OVER w=count(*) OVER w THEN round(sum(average*credits) OVER w/sum(credits) OVER w,2) END AS term_average,
 average IS NOT NULL AND CASE WHEN compensate_within THEN average>=10 ELSE all_pass END AS direct
 FROM ues WINDOW w AS (PARTITION BY id,semester)
 ), retained AS (
 SELECT *,coalesce(direct OR (compensate_between AND term_average>=10),false) AS acquired FROM terms
 ), totals AS (
 SELECT id,anonymous_code,sum(credits) AS planned,coalesce(sum(credits) FILTER(WHERE acquired),0) AS earned,
 coalesce(sum(credits) FILTER(WHERE acquired AND semester='S1'),0) AS s1,coalesce(sum(credits) FILTER(WHERE acquired AND semester='S2'),0) AS s2,
 count(*) FILTER(WHERE average IS NULL)::int AS missing,
 CASE WHEN count(average)=count(*) THEN round(sum(average*credits)/sum(credits),2) END AS average,
 jsonb_agg(jsonb_build_object('id',unit_id,'code',code,'name',name,'semester',semester,'credits',credits,'average',average,'acquired',acquired) ORDER BY semester,code) AS units
 FROM retained GROUP BY id,anonymous_code
 )
 SELECT *,planned-earned AS debt,CASE WHEN missing>0 OR planned<>60 THEN 'Incomplet' WHEN earned=60 THEN 'Admis' WHEN scolia_promotion_eligible('ESU',NULL,earned,planned,true,NULL) THEN 'Admissible avec dettes' ELSE 'Seuil non atteint' END AS outcome
 FROM totals ORDER BY missing,average DESC NULLS LAST,anonymous_code`,[i,p,second]);return rows;
}
export async function lmdAction(action:string,b:Record<string,unknown>,a:Account):Promise<{status:number;error?:string}>{
 if(!['admin','secretary'].includes(a.role))return {status:403,error:'Accès refusé.'};
 const p=text(b.promotion_id,36);if(!uuid(p))return {status:400,error:'Promotion invalide.'};
 try{return await tx(async c=>{
 const i=a.institution_id;await c.query('SELECT id FROM institutions WHERE id=$1 FOR UPDATE',[i]);
 const {rows:[promo]}=await c.query("SELECT p.id,p.year_id FROM promotions p JOIN institutions s ON s.id=p.institution_id JOIN academic_years y ON y.institution_id=p.institution_id AND y.id=p.year_id WHERE p.institution_id=$1 AND p.id=$2 AND s.kind='ESU' AND p.active AND y.is_current AND NOT y.closed",[i,p]);
 if(!promo)return {status:404,error:'Promotion LMD ouverte introuvable.'};
 const {rows:[program]}=await c.query('SELECT * FROM lmd_programs WHERE institution_id=$1 AND promotion_id=$2',[i,p]);
 const audit=async(subject:string)=>{await c.query('INSERT INTO audit_events(institution_id,actor_id,action,subject_id) VALUES($1,$2,$3,$4)',[i,a.id,action,subject]);};
 if(action==='lmd-program'){
  if(a.role!=='admin')return {status:403,error:'Réservé à l’administrateur.'};
  if(program?.validated_at)return {status:409,error:'Maquette validée.'};
  if(!['yes','no'].includes(String(b.within))||!['yes','no'].includes(String(b.between))||(b.between==='yes'&&b.within!=='yes'))return {status:400,error:'Règles de compensation invalides.'};
  await c.query('INSERT INTO lmd_programs(institution_id,year_id,promotion_id,compensate_within,compensate_between) VALUES($1,$2,$3,$4,$5) ON CONFLICT(institution_id,promotion_id) DO UPDATE SET compensate_within=excluded.compensate_within,compensate_between=excluded.compensate_between',[i,promo.year_id,p,b.within==='yes',b.between==='yes']);await audit(p);return {status:200};
 }
 if(!program)return {status:409,error:'Configurez la maquette.'};
 if(action==='lmd-validate'){
  if(a.role!=='admin')return {status:403,error:'Réservé à l’administrateur.'};
  if(program.validated_at)return {status:409,error:'Maquette déjà validée.'};
  if(b.confirm!=='yes')return {status:400,error:'Confirmez les règles de validation.'};
  const {rows:units}=await c.query('SELECT u.semester,u.credits,(SELECT count(*)::int FROM lmd_elements e WHERE e.institution_id=u.institution_id AND e.promotion_id=u.promotion_id AND e.unit_id=u.id) AS elements FROM lmd_units u WHERE u.institution_id=$1 AND u.promotion_id=$2',[i,p]);
  const total=(s:string)=>units.filter(u=>u.semester===s).reduce((n,u)=>n+Math.round(Number(u.credits)*100),0);
  if(total('S1')!==3000||total('S2')!==3000||units.some(u=>!u.elements))return {status:409,error:'30 crédits d’UE par semestre et au moins un EC par UE sont requis.'};
  await c.query('UPDATE lmd_programs SET validated_at=now(),validated_by=$1 WHERE institution_id=$2 AND promotion_id=$3',[a.id,i,p]);await audit(p);return {status:200};
 }
 if(action==='lmd-unit'||action==='lmd-element'){
  if(program.validated_at)return {status:409,error:'Maquette figée.'};
  const code=text(b.code,16).toUpperCase(),name=text(b.name,120);
  if(!/^[A-Z0-9]{1,16}$/.test(code)||!name)return {status:400,error:'Code ou nom invalide.'};
  if(action==='lmd-unit'){
   if(!['S1','S2'].includes(String(b.semester))||!dec(b.credits,30)||Number(b.credits)<=0)return {status:400,error:'Semestre ou crédits invalides.'};
   const {rows:[sum]}=await c.query('SELECT coalesce(sum(credits),0)+$3::numeric AS total FROM lmd_units WHERE institution_id=$1 AND promotion_id=$2 AND semester=$4',[i,p,b.credits,b.semester]);
   if(Number(sum.total)>30)return {status:409,error:'Maximum de 30 crédits par semestre.'};
   const {rows:[u]}=await c.query('INSERT INTO lmd_units(institution_id,promotion_id,code,name,semester,credits) VALUES($1,$2,$3,$4,$5,$6) RETURNING id',[i,p,code,name,b.semester,b.credits]);await audit(u.id);return {status:200};
  }
  if(!uuid(b.unit_id)||!dec(b.weight,10000)||Number(b.weight)<=0)return {status:400,error:'UE ou pondération invalide.'};
  if(!(await c.query('SELECT id FROM lmd_units WHERE institution_id=$1 AND promotion_id=$2 AND id=$3',[i,p,b.unit_id])).rowCount)return {status:404,error:'UE introuvable.'};
  const {rows:[e]}=await c.query('INSERT INTO lmd_elements(institution_id,promotion_id,unit_id,code,name,weight) VALUES($1,$2,$3,$4,$5,$6) RETURNING id',[i,p,b.unit_id,code,name,b.weight]);await audit(e.id);return {status:200};
 }
 if(['lmd-publish-s1','lmd-close-first','lmd-close-final'].includes(action)){
  if(a.role!=='admin')return {status:403,error:'Publication réservée à l’administrateur.'};
  if(!program.validated_at)return {status:409,error:'Maquette non validée.'};
  const {rows:[session]}=await c.query('SELECT * FROM lmd_sessions WHERE institution_id=$1 AND promotion_id=$2',[i,p]);
  const stage=session?.status??'Ouverte';
  const password=typeof b.password==='string'&&b.password.length<=128?b.password:'',key=digest('lmd-confirm|'+i+'|'+a.id);
  const {rows:[lim]}=await c.query("INSERT INTO login_limits(key,window_start,attempts) VALUES($1,now(),1) ON CONFLICT(key) DO UPDATE SET attempts=CASE WHEN login_limits.window_start<now()-interval '15 minutes' THEN 1 ELSE login_limits.attempts+1 END,window_start=CASE WHEN login_limits.window_start<now()-interval '15 minutes' THEN now() ELSE login_limits.window_start END RETURNING attempts",[key]);
  if(lim.attempts>5)return {status:429,error:'Réessayez dans 15 minutes.'};
  const {rows:[actor]}=await c.query("SELECT password_hash FROM accounts WHERE institution_id=$1 AND id=$2 AND active AND role='admin'",[i,a.id]);
  if(!actor||!password||!await verifyPassword(password,actor.password_hash))return {status:403,error:'Mot de passe incorrect.'};
  await c.query('DELETE FROM login_limits WHERE key=$1',[key]);
  if(action==='lmd-publish-s1'){
   if(stage!=='Ouverte')return {status:409,error:'Premier semestre déjà publié.'};
   const rows=await lmdResults(c,i,p);
   if(!rows.length||rows.some(r=>r.units.filter((u:any)=>u.semester==='S1').some((u:any)=>u.average===null)))return {status:409,error:'Complétez toutes les notes du S1.'};
   const snap=rows.map(r=>({id:r.id,credits:r.s1,units:r.units.filter((u:any)=>u.semester==='S1')}));
   await c.query("INSERT INTO lmd_sessions(institution_id,promotion_id,status,s1_results,s1_by,s1_at) VALUES($1,$2,'S1Publie',$3,$4,now())",[i,p,JSON.stringify(snap),a.id]);await audit(p);return {status:200};
  }
  if(action==='lmd-close-first'){
   if(stage!=='S1Publie')return {status:409,error:'Publiez le S1 avant de clôturer la première session.'};
   const rows=await lmdResults(c,i,p);
   if(!rows.length||rows.some(r=>r.missing>0||Number(r.planned)!==60))return {status:409,error:'Complétez toutes les notes de première session.'};
   const first=await snapshotIdentities(c,i,p,rows.map(r=>({...r,outcome:Number(r.earned)===60?'Admis':'Deuxième session'})));
   const pending=first.some(r=>r.outcome==='Deuxième session');
   await c.query("UPDATE lmd_sessions SET status=$1,first_results=$2,first_by=$3,first_at=now(),final_results=$4,final_by=CASE WHEN $1='Cloturee' THEN $3::uuid END,final_at=CASE WHEN $1='Cloturee' THEN now() END WHERE institution_id=$5 AND promotion_id=$6",[pending?'DeuxiemeSession':'Cloturee',JSON.stringify(first),a.id,pending?null:JSON.stringify(first),i,p]);await audit(p);return {status:200};
  }
  if(stage!=='DeuxiemeSession')return {status:409,error:'Deuxième session non ouverte.'};
  if(b.confirm!=='yes')return {status:400,error:'Confirmez que les notes disponibles sont définitives. Les absences conservent la note de première session.'};
  const rows=await lmdResults(c,i,p,true);
  if(!rows.length||rows.some(r=>r.missing>0||Number(r.planned)!==60))return {status:409,error:'Dossiers incomplets.'};
  const frozenNames=new Map((session.first_results as any[]).map(r=>[r.id,r.identity??null]));
  const final=rows.map(r=>({...r,identity:frozenNames.get(r.id)??null,outcome:Number(r.earned)===60?'Admis':Number(r.earned)>=45?'Admis avec dettes':'Ajourné'}));
  for(const r of final.filter(r=>r.outcome==='Admis avec dettes')){
   for(const u of r.units.filter((u:any)=>!u.acquired))await c.query('INSERT INTO lmd_debts(institution_id,promotion_id,enrollment_id,unit_id,credits,unit_code,unit_name,semester) VALUES($1,$2,$3,$4,$5,$6,$7,$8)',[i,p,r.id,u.id,u.credits,u.code,u.name,u.semester]);
  }
  await c.query("UPDATE lmd_sessions SET status='Cloturee',final_results=$1,final_by=$2,final_at=now() WHERE institution_id=$3 AND promotion_id=$4",[JSON.stringify(final),a.id,i,p]);await audit(p);return {status:200};
 }
 if(action!=='lmd-mark')return {status:404,error:'Action inconnue.'};
 if(!program.validated_at)return {status:409,error:'Validez la maquette avant les cotations.'};
 const enrollment=text(b.enrollment_id,36),element=text(b.element_id,36);
 if(!uuid(enrollment)||!uuid(element)||!dec(b.score,20))return {status:400,error:'Note ou identifiant invalide.'};
 if(!(await c.query("SELECT id FROM enrollments WHERE institution_id=$1 AND promotion_id=$2 AND id=$3 AND status='Actif'",[i,p,enrollment])).rowCount||!(await c.query('SELECT id FROM lmd_elements WHERE institution_id=$1 AND promotion_id=$2 AND id=$3',[i,p,element])).rowCount)return {status:404,error:'Étudiant ou EC introuvable.'};
 const {rows:[session]}=await c.query('SELECT * FROM lmd_sessions WHERE institution_id=$1 AND promotion_id=$2',[i,p]);
 const {rows:[elementInfo]}=await c.query('SELECT u.id AS unit_id,u.semester FROM lmd_elements e JOIN lmd_units u ON u.institution_id=e.institution_id AND u.promotion_id=e.promotion_id AND u.id=e.unit_id WHERE e.institution_id=$1 AND e.promotion_id=$2 AND e.id=$3',[i,p,element]);
 const stage=session?.status??'Ouverte',attempt=Number(b.session??1);
 if(![1,2].includes(attempt))return {status:400,error:'Session invalide.'};
 if(attempt===1&&(stage==='Cloturee'||stage==='DeuxiemeSession'||stage==='S1Publie'&&elementInfo.semester==='S1'))return {status:409,error:'Notes de première session verrouillées.'};
 if(attempt===2){
  if(stage!=='DeuxiemeSession')return {status:409,error:'Deuxième session non ouverte.'};
  const first=(session.first_results as any[]).find(r=>r.id===enrollment);
  if(!first||!first.units.some((u:any)=>u.id===elementInfo.unit_id&&!u.acquired))return {status:409,error:'UE déjà acquise ou étudiant non autorisé au rattrapage.'};
 }
 const {rows:[old]}=await c.query('SELECT score FROM lmd_marks WHERE institution_id=$1 AND promotion_id=$2 AND enrollment_id=$3 AND element_id=$4 AND session=$5',[i,p,enrollment,element,attempt]);
 if(old&&b.confirm_replace!=='yes')return {status:409,error:'Confirmez la correction.'};
 await c.query('INSERT INTO lmd_marks(institution_id,promotion_id,enrollment_id,element_id,session,score,recorded_by) VALUES($1,$2,$3,$4,$7,$5,$6) ON CONFLICT(institution_id,promotion_id,enrollment_id,element_id,session) DO UPDATE SET score=excluded.score,recorded_by=excluded.recorded_by,updated_at=now()',[i,p,enrollment,element,b.score,a.id,attempt]);await audit(enrollment+':'+element+':S'+attempt+':'+(old?.score??'absent')+'→'+b.score);return {status:200};
 });}catch(e){if((e as {code?:string}).code==='23505')return {status:409,error:'Code déjà utilisé.'};throw e;}
}
