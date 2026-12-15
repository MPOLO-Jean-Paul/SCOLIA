import {tx} from './db';
import {snapshotIdentities} from './academic-documents';
import {verifyPassword,digest,type Account} from './auth';
import type {PoolClient} from 'pg';
export const epstActions=['epst-configure','epst-subject','epst-score','epst-observation','epst-close-first','epst-repechage','epst-close-final'];
const uuid=(x:unknown)=>typeof x==='string'&&/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(x);
const text=(x:unknown,max:number)=>typeof x==='string'&&x.length<=max?x.trim():'';
const decimal=(x:unknown)=>typeof x==='string'&&/^\d{1,4}(\.\d{1,2})?$/.test(x)&&Number(x)<=1000;
export async function epstResults(c:PoolClient,i:string,p:string){
 const {rows}=await c.query(`WITH assessments AS (
 SELECT enrollment_id,subject_id,period_id,sum(score) AS earned,sum(max_score) AS max FROM epst_scores WHERE institution_id=$1 AND promotion_id=$2 GROUP BY enrollment_id,subject_id,period_id
 ), cells AS (
 SELECT e.id,e.anonymous_code,s.id AS subject_id,s.code AS subject_code,s.name AS subject_name,s.period_max*CASE WHEN d.is_exam THEN r.exam_factor ELSE 1 END AS max,
 round(a.earned/nullif(a.max,0)*s.period_max*CASE WHEN d.is_exam THEN r.exam_factor ELSE 1 END,2) AS points
 FROM enrollments e JOIN epst_class_rules r ON r.institution_id=e.institution_id AND r.promotion_id=e.promotion_id AND r.cycle<>'Maternelle'
 JOIN epst_subjects s ON s.institution_id=r.institution_id AND s.promotion_id=r.promotion_id
 JOIN epst_periods d ON d.institution_id=r.institution_id AND d.promotion_id=r.promotion_id
 LEFT JOIN assessments a ON a.enrollment_id=e.id AND a.subject_id=s.id AND a.period_id=d.id
 WHERE e.institution_id=$1 AND e.promotion_id=$2 AND e.status='Actif'
 ), branches AS (SELECT id,anonymous_code,subject_id,subject_code,subject_name,sum(max) AS max,sum(points) AS points,count(*) FILTER(WHERE points IS NULL)::int AS missing FROM cells GROUP BY id,anonymous_code,subject_id,subject_code,subject_name),
 totals AS (SELECT id,anonymous_code,sum(max) AS max,sum(points) AS points,sum(missing)::int AS missing,count(*) FILTER(WHERE missing=0 AND points<max/2)::int AS failed,coalesce(jsonb_agg(subject_id ORDER BY subject_id) FILTER(WHERE missing=0 AND points<max/2),'[]'::jsonb) AS failed_ids,jsonb_agg(jsonb_build_object('id',subject_id,'code',subject_code,'name',subject_name,'max',max,'points',points,'missing',missing) ORDER BY subject_code,subject_id) AS subjects FROM branches GROUP BY id,anonymous_code),
 results AS (SELECT *,CASE WHEN missing=0 THEN round(points/nullif(max,0)*100,2) END AS percent FROM totals)
 SELECT id,anonymous_code,max,CASE WHEN missing=0 THEN points END AS points,missing,failed,failed_ids,subjects,percent,
 CASE WHEN missing>0 THEN 'Incomplet' WHEN scolia_promotion_eligible('EPST',percent,NULL,NULL,true,failed) THEN 'Seuil atteint' ELSE 'Seuil non atteint' END AS outcome,
 CASE WHEN missing=0 THEN rank() OVER(PARTITION BY (missing=0) ORDER BY percent DESC NULLS LAST) END AS rank FROM results ORDER BY missing,percent DESC NULLS LAST,anonymous_code`,[i,p]);return rows;
}
export async function epstAction(action:string,b:Record<string,unknown>,a:Account):Promise<{status:number;error?:string}>{
 if(!['admin','secretary'].includes(a.role))return {status:403,error:'Accès refusé.'};
 const p=text(b.promotion_id,36);if(!uuid(p))return {status:400,error:'Promotion invalide.'};
 try{return await tx(async c=>{
  const i=a.institution_id;await c.query('SELECT id FROM institutions WHERE id=$1 FOR UPDATE',[i]);
  const {rows:[promo]}=await c.query("SELECT p.id,p.year_id FROM promotions p JOIN institutions s ON s.id=p.institution_id JOIN academic_years y ON y.institution_id=p.institution_id AND y.id=p.year_id WHERE p.institution_id=$1 AND p.id=$2 AND s.kind='EPST' AND y.is_current AND NOT y.closed AND p.active",[i,p]);if(!promo)return {status:404,error:'Classe EPST ouverte introuvable.'};
  const {rows:[rule]}=await c.query('SELECT * FROM epst_class_rules WHERE institution_id=$1 AND promotion_id=$2',[i,p]);
  const audit=async(id:string)=>{await c.query('INSERT INTO audit_events(institution_id,actor_id,action,subject_id) VALUES($1,$2,$3,$4)',[i,a.id,action,id]);};
  if(action==='epst-configure'){
   if(a.role!=='admin')return {status:403,error:'Validation réservée à l’administrateur.'};
   if(rule)return {status:409,error:'Règlement déjà validé.'};
   const cycle=text(b.cycle,20),work=Number(b.work_periods),factor=Number(b.exam_factor);
   if(!['Primaire','Secondaire','Maternelle'].includes(cycle)||!['1','2','3'].includes(String(b.work_periods))||!decimal(b.exam_factor)||factor<1||factor>4||Math.round(factor*10)!==factor*10||b.confirm!=='yes')return {status:400,error:'Paramètres et confirmation requis.'};
   const terms=cycle==='Secondaire'?2:3;
   await c.query('INSERT INTO epst_class_rules(institution_id,year_id,promotion_id,cycle,terms,work_periods,exam_factor,validated_by) VALUES($1,$2,$3,$4,$5,$6,$7,$8)',[i,promo.year_id,p,cycle,terms,work,factor,a.id]);
   let ordinal=0;for(let t=1;t<=terms;t++){
    if(cycle==='Maternelle'){await c.query('INSERT INTO epst_periods(institution_id,promotion_id,ordinal,term,code,is_exam) VALUES($1,$2,$3,$4,$5,false)',[i,p,++ordinal,t,'OBS'+t]);continue;}
    for(let w=1;w<=work;w++)await c.query('INSERT INTO epst_periods(institution_id,promotion_id,ordinal,term,code,is_exam) VALUES($1,$2,$3,$4,$5,false)',[i,p,++ordinal,t,'T'+t+'P'+w]);
    await c.query('INSERT INTO epst_periods(institution_id,promotion_id,ordinal,term,code,is_exam) VALUES($1,$2,$3,$4,$5,true)',[i,p,++ordinal,t,'EX'+t]);
   }
   await audit(p);return {status:200};
  }
  if(!rule)return {status:409,error:'Validez d’abord le règlement de la classe.'};
  const {rows:[session]}=await c.query('SELECT * FROM epst_sessions WHERE institution_id=$1 AND promotion_id=$2',[i,p]);
  if(['epst-close-first','epst-close-final','epst-repechage'].includes(action)){
   if(rule.cycle==='Maternelle')return {status:400,error:'Pas de délibération chiffrée en maternelle.'};
   if(action!=='epst-repechage'){
    if(a.role!=='admin')return {status:403,error:'Clôture réservée à l’administrateur.'};
    const password=text(b.password,128),key=digest('epst-confirm|'+i+'|'+a.id);
    const {rows:[lim]}=await c.query("INSERT INTO login_limits(key,window_start,attempts) VALUES($1,now(),1) ON CONFLICT(key) DO UPDATE SET attempts=CASE WHEN login_limits.window_start<now()-interval '15 minutes' THEN 1 ELSE login_limits.attempts+1 END,window_start=CASE WHEN login_limits.window_start<now()-interval '15 minutes' THEN now() ELSE login_limits.window_start END RETURNING attempts",[key]);
    if(lim.attempts>5)return {status:429,error:'Réessayez dans 15 minutes.'};
    const {rows:[actor]}=await c.query("SELECT password_hash FROM accounts WHERE institution_id=$1 AND id=$2 AND active AND role='admin'",[i,a.id]);
    if(!actor||!password||!await verifyPassword(password,actor.password_hash))return {status:403,error:'Mot de passe incorrect.'};
    await c.query('DELETE FROM login_limits WHERE key=$1',[key]);
   }
   if(action==='epst-close-first'){
    if(session)return {status:409,error:'Première session déjà clôturée.'};
    if(!/^[0-5]$/.test(String(b.max_repechage))||b.confirm!=='yes')return {status:400,error:'Confirmez le nombre de branches autorisées au repêchage.'};
    const limit=Number(b.max_repechage),rows=await epstResults(c,i,p);
    if(!rows.length||rows.some(r=>r.missing>0))return {status:409,error:'Complétez les évaluations avant clôture.'};
    const first=await snapshotIdentities(c,i,p,rows.map(r=>({...r,decision:Number(r.percent)<50?'Redouble':r.failed===0?'Passe':r.failed<=limit?'Repêchage':'Redouble'})));
    const pending=first.some(r=>r.decision==='Repêchage');
    await c.query('INSERT INTO epst_sessions(institution_id,promotion_id,status,max_repechage,first_results,final_results,closed_by,final_closed_at,final_closed_by) VALUES($1,$2,$3,$4,$5,$6,$7,CASE WHEN $3=\'Cloturee\' THEN now() END,CASE WHEN $3=\'Cloturee\' THEN $7::uuid END)',[i,p,pending?'Repechage':'Cloturee',limit,JSON.stringify(first),pending?null:JSON.stringify(first),a.id]);await audit(p);return {status:200};
   }
   if(!session||session.status!=='Repechage')return {status:409,error:'Session de repêchage non ouverte.'};
   const first=session.first_results as {id:string;decision:string;failed_ids:string[]}[];
   if(action==='epst-repechage'){
    const e=text(b.enrollment_id,36),sub=text(b.subject_id,36),row=first.find(r=>r.id===e&&r.decision==='Repêchage');
    if(!uuid(e)||!uuid(sub)||!row?.failed_ids.includes(sub))return {status:404,error:'Branche non autorisée au repêchage.'};
    if(!decimal(b.score)||!decimal(b.max_score)||Number(b.max_score)<=0||Number(b.score)>Number(b.max_score))return {status:400,error:'Points invalides.'};
    const {rows:[old]}=await c.query('SELECT score,max_score FROM epst_repechage_marks WHERE institution_id=$1 AND promotion_id=$2 AND enrollment_id=$3 AND subject_id=$4',[i,p,e,sub]);
    if(old&&b.confirm_replace!=='yes')return {status:409,error:'Confirmez la correction.'};
    await c.query('INSERT INTO epst_repechage_marks(institution_id,promotion_id,enrollment_id,subject_id,score,max_score,recorded_by) VALUES($1,$2,$3,$4,$5,$6,$7) ON CONFLICT(institution_id,promotion_id,enrollment_id,subject_id) DO UPDATE SET score=excluded.score,max_score=excluded.max_score,recorded_by=excluded.recorded_by',[i,p,e,sub,b.score,b.max_score,a.id]);await audit(e+':'+sub+':'+(old?old.score+'/'+old.max_score:'absent')+'→'+b.score+'/'+b.max_score);return {status:200};
   }
   const {rows:marks}=await c.query('SELECT enrollment_id,subject_id,score,max_score,score>=max_score/2 AS passed FROM epst_repechage_marks WHERE institution_id=$1 AND promotion_id=$2',[i,p]);
   for(const r of first.filter(r=>r.decision==='Repêchage'))if(r.failed_ids.some(id=>!marks.some(m=>m.enrollment_id===r.id&&m.subject_id===id)))return {status:409,error:'Toutes les épreuves de repêchage doivent être cotées.'};
   const final=first.map(r=>r.decision!=='Repêchage'?r:{...r,decision:r.failed_ids.every(id=>marks.some(m=>m.enrollment_id===r.id&&m.subject_id===id&&m.passed))?'Passe après repêchage':'Redouble',repechage:marks.filter(m=>m.enrollment_id===r.id)});
   await c.query("UPDATE epst_sessions SET status='Cloturee',final_results=$1,final_closed_at=now(),final_closed_by=$2 WHERE institution_id=$3 AND promotion_id=$4",[JSON.stringify(final),a.id,i,p]);await audit(p);return {status:200};
  }
  if(session)return {status:409,error:'Première session clôturée : évaluations et branches figées.'};
  if(action==='epst-subject'){
   const code=text(b.code,16).toUpperCase(),name=text(b.name,120);
   if(rule.cycle==='Maternelle'||! /^[A-Z0-9]{1,16}$/.test(code)||!name||!decimal(b.period_max)||Number(b.period_max)<=0)return {status:400,error:'Branche ou maxima invalide.'};
   const {rows:[r]}=await c.query('INSERT INTO epst_subjects(institution_id,promotion_id,code,name,period_max) VALUES($1,$2,$3,$4,$5) RETURNING id',[i,p,code,name,b.period_max]);await audit(r.id);return {status:200};
  }
  const enrollment=text(b.enrollment_id,36),period=text(b.period_id,36);
  if(!uuid(enrollment)||!uuid(period))return {status:400,error:'Élève ou période invalide.'};
  if(!(await c.query("SELECT id FROM enrollments WHERE institution_id=$1 AND promotion_id=$2 AND id=$3 AND status='Actif'",[i,p,enrollment])).rowCount||!(await c.query('SELECT id FROM epst_periods WHERE institution_id=$1 AND promotion_id=$2 AND id=$3',[i,p,period])).rowCount)return {status:404,error:'Élève ou période introuvable.'};
  if(action==='epst-observation'){
   const observation=text(b.observation,1000);if(rule.cycle!=='Maternelle'||!observation)return {status:400,error:'Observation maternelle obligatoire.'};
   await c.query('INSERT INTO epst_observations(institution_id,promotion_id,enrollment_id,period_id,observation,recorded_by) VALUES($1,$2,$3,$4,$5,$6) ON CONFLICT(institution_id,promotion_id,enrollment_id,period_id) DO UPDATE SET observation=excluded.observation,recorded_by=excluded.recorded_by,updated_at=now()',[i,p,enrollment,period,observation,a.id]);await audit(enrollment+':'+period);return {status:200};
  }
  if(action!=='epst-score')return {status:404,error:'Action inconnue.'};
  const subject=text(b.subject_id,36),code=text(b.evaluation_code,16).toUpperCase();
  if(rule.cycle==='Maternelle'||!uuid(subject)||! /^[A-Z0-9]{1,16}$/.test(code)||!decimal(b.score)||!decimal(b.max_score)||Number(b.max_score)<=0||Number(b.score)>Number(b.max_score))return {status:400,error:'Cote ou évaluation invalide.'};
  if(!(await c.query('SELECT id FROM epst_subjects WHERE institution_id=$1 AND promotion_id=$2 AND id=$3',[i,p,subject])).rowCount)return {status:404,error:'Branche introuvable.'};
  const {rows:[old]}=await c.query('SELECT score,max_score FROM epst_scores WHERE institution_id=$1 AND promotion_id=$2 AND enrollment_id=$3 AND subject_id=$4 AND period_id=$5 AND evaluation_code=$6',[i,p,enrollment,subject,period,code]);
  if(old&&b.confirm_replace!=='yes')return {status:409,error:'Confirmez la correction de cette évaluation.'};
  await c.query('INSERT INTO epst_scores(institution_id,promotion_id,enrollment_id,subject_id,period_id,evaluation_code,score,max_score,recorded_by) VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9) ON CONFLICT(institution_id,promotion_id,enrollment_id,subject_id,period_id,evaluation_code) DO UPDATE SET score=excluded.score,max_score=excluded.max_score,recorded_by=excluded.recorded_by,updated_at=now()',[i,p,enrollment,subject,period,code,b.score,b.max_score,a.id]);await audit(enrollment+':'+subject+':'+period+':'+code+':'+(old?old.score+'/'+old.max_score:'absent')+'→'+b.score+'/'+b.max_score);return {status:200};
 });}catch(e){if((e as {code?:string}).code==='23505')return {status:409,error:'Code déjà utilisé.'};throw e;}
}
