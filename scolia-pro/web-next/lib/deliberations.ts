import {tx} from './db';
import {snapshotIdentities} from './academic-documents';
import {verifyPassword,digest,type Account} from './auth';
import type {PoolClient} from 'pg';
export const deliberationActions=['jury-decision','deliberation-close','deliberation-reopen'];
const uuid=(x:unknown)=>typeof x==='string'&&/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(x);
const text=(x:unknown,max:number)=>typeof x==='string'&&x.length<=max?x.trim():'';
export async function calculateResults(c:PoolClient,i:string,promotion:string,period:string,profile:string){
 const {rows}=await c.query(`WITH inputs AS (
 SELECT e.id,e.anonymous_code,c.id AS course_id,c.number AS course_number,c.name AS course_name,c.max_score AS max,c.semester,
 CASE WHEN c.semester IN ('JuryEpreuve','JuryBloc') THEN jm.value WHEN $3='S1' OR ($3='Annuel' AND c.semester='S1') THEN m1.value WHEN $3='S2' OR ($3='Annuel' AND c.semester='S2') THEN m2.value ELSE round((m1.value+m2.value)/2,2) END AS base,app.value AS support
 FROM enrollments e JOIN courses c ON c.institution_id=e.institution_id AND c.year_id=e.year_id AND c.promotion_id=e.promotion_id AND c.active AND ($3='Annuel' OR c.semester IN ($3,'Annuel'))
 LEFT JOIN course_marks m1 ON m1.institution_id=e.institution_id AND m1.enrollment_id=e.id AND m1.course_id=c.id AND m1.kind='S1'
 LEFT JOIN course_marks m2 ON m2.institution_id=e.institution_id AND m2.enrollment_id=e.id AND m2.course_id=c.id AND m2.kind='S2'
 LEFT JOIN course_marks app ON app.institution_id=e.institution_id AND app.enrollment_id=e.id AND app.course_id=c.id AND app.kind='Appui'
 LEFT JOIN course_marks jm ON jm.institution_id=e.institution_id AND jm.enrollment_id=e.id AND jm.course_id=c.id AND jm.kind='Jury'
 WHERE e.institution_id=$1 AND e.promotion_id=$2 AND e.status='Actif'
 ), points AS (SELECT *,CASE WHEN base IS NULL THEN NULL ELSE round(base+CASE WHEN semester NOT IN ('JuryEpreuve','JuryBloc') AND base<=max*0.75 THEN least(max-base,coalesce(support,0)*max*0.025) ELSE 0 END,2) END AS retained FROM inputs),
 totals AS (SELECT id,anonymous_code,sum(max) AS max,coalesce(sum(retained),0) AS points,coalesce(sum(retained) FILTER(WHERE semester='JuryEpreuve'),0) AS total1,coalesce(sum(max) FILTER(WHERE semester='JuryEpreuve'),0) AS total1_max,coalesce(sum(retained) FILTER(WHERE semester NOT IN ('JuryEpreuve','JuryBloc')),0) AS subtotal1,coalesce(sum(max) FILTER(WHERE semester NOT IN ('JuryEpreuve','JuryBloc')),0) AS subtotal1_max,coalesce(sum(retained) FILTER(WHERE semester='JuryBloc'),0) AS subtotal2,coalesce(sum(max) FILTER(WHERE semester='JuryBloc'),0) AS subtotal2_max,count(*) FILTER(WHERE retained IS NULL)::int AS missing,count(*) FILTER(WHERE retained<max/2)::int AS failed,jsonb_agg(jsonb_build_object('id',course_id,'name',course_name,'number',course_number,'semester',semester,'max',max,'points',retained,'base',base,'support',support) ORDER BY course_number,course_id) AS courses FROM points GROUP BY id,anonymous_code),
 results AS (SELECT *,round(points/nullif(max,0)*100,2) AS percent FROM totals)
 SELECT *,CASE WHEN missing>0 THEN 'Incomplet' WHEN scolia_promotion_eligible($4::text,percent,NULL,NULL,missing=0,failed) THEN 'Admis' ELSE 'Ajourné' END AS outcome,CASE WHEN percent>=90 THEN 'A' WHEN percent>=80 THEN 'B' WHEN percent>=70 THEN 'C' WHEN percent>=60 THEN 'D' ELSE 'E' END AS mention,CASE WHEN missing=0 THEN rank() OVER(PARTITION BY (missing=0) ORDER BY percent DESC) END AS rank FROM results ORDER BY missing,percent DESC,anonymous_code`,[i,promotion,period,profile]);return rows;
}
export async function periodLocked(c:PoolClient,i:string,promotion:string,semester?:string,kind?:string){
 const {rows:[r]}=await c.query("SELECT EXISTS(SELECT 1 FROM deliberation_sessions WHERE institution_id=$1 AND promotion_id=$2 AND status='Cloturee' AND ($3::text IS NULL OR period='Annuel' OR ($4::text IN ('S1','S2') AND period=$4) OR (($4::text IS NULL OR $4='Appui') AND ($3='Annuel' OR period=$3)))) AS locked",[i,promotion,semester??null,kind??null]);return r.locked as boolean;
}
export async function deliberationAction(action:string,b:Record<string,unknown>,a:Account):Promise<{status:number;error?:string}>{
 if(!['admin','secretary'].includes(a.role)||(action==='deliberation-reopen'&&a.role!=='admin'))return {status:403,error:'Accès refusé.'};
 const period=text(b.period,10),promotion=text(b.promotion_id,36),reason=text(b.reason,500);
 if(!uuid(promotion)||!['S1','S2','Annuel'].includes(period))return {status:400,error:'Promotion ou période invalide.'};
 return tx(async c=>{
  const i=a.institution_id;await c.query('SELECT id FROM institutions WHERE id=$1 FOR UPDATE',[i]);
  const {rows:[p]}=await c.query("SELECT p.id,p.year_id,s.kind FROM promotions p JOIN academic_years y ON y.institution_id=p.institution_id AND y.id=p.year_id JOIN institutions s ON s.id=p.institution_id WHERE p.institution_id=$1 AND p.id=$2 AND y.is_current AND NOT y.closed AND s.kind IN ('ITM','IEM')",[i,promotion]);
  if(!p)return {status:404,error:'Promotion ou année ouverte introuvable.'};
  const {rows:[session]}=await c.query('SELECT * FROM deliberation_sessions WHERE institution_id=$1 AND promotion_id=$2 AND period=$3',[i,promotion,period]);
  const audit=async(subject:string)=>{await c.query('INSERT INTO audit_events(institution_id,actor_id,action,subject_id) VALUES($1,$2,$3,$4)',[i,a.id,action,subject]);};
  if(action==='deliberation-reopen'||action==='deliberation-close'){
   const password=typeof b.password==='string'&&b.password.length<=128?b.password:'';
   const key=digest('jury-confirm|'+i+'|'+a.id);
   const {rows:[lim]}=await c.query("INSERT INTO login_limits(key,window_start,attempts) VALUES($1,now(),1) ON CONFLICT(key) DO UPDATE SET attempts=CASE WHEN login_limits.window_start<now()-interval '15 minutes' THEN 1 ELSE login_limits.attempts+1 END,window_start=CASE WHEN login_limits.window_start<now()-interval '15 minutes' THEN now() ELSE login_limits.window_start END RETURNING attempts",[key]);
   if(lim.attempts>5)return {status:429,error:'Réessayez dans 15 minutes.'};
   const {rows:[actor]}=await c.query('SELECT password_hash FROM accounts WHERE institution_id=$1 AND id=$2 AND active AND role=$3',[i,a.id,a.role]);
   if(!actor||!password||!await verifyPassword(password,actor.password_hash))return {status:403,error:'Mot de passe incorrect.'};
   await c.query('DELETE FROM login_limits WHERE key=$1',[key]);
  }
  if(action==='deliberation-reopen'){
   if(!session||session.status!=='Cloturee')return {status:409,error:'Session non clôturée.'};
   if(reason.length<5)return {status:400,error:'Motif de réouverture obligatoire.'};
   if(period!=='Annuel'&&(await c.query("SELECT id FROM deliberation_sessions WHERE institution_id=$1 AND promotion_id=$2 AND period='Annuel' AND status='Cloturee'",[i,promotion])).rowCount)return {status:409,error:'Rouvrez d’abord le jury annuel.'};
   await c.query('UPDATE deliberation_snapshots SET reopened_by=$1,reopened_at=clock_timestamp(),reopen_reason=$2 WHERE institution_id=$3 AND session_id=$4 AND revision=$5',[a.id,reason,i,session.id,session.revision]);
   await c.query("UPDATE deliberation_sessions SET status='Ouverte' WHERE institution_id=$1 AND id=$2",[i,session.id]);await audit(session.id);return {status:200};
  }
  if(session?.status==='Cloturee')return {status:409,error:'Session clôturée.'};
  if(period!=='Annuel'&&(await c.query("SELECT id FROM deliberation_sessions WHERE institution_id=$1 AND promotion_id=$2 AND period='Annuel' AND status='Cloturee'",[i,promotion])).rowCount)return {status:409,error:'Jury annuel clôturé.'};
  const rows=await calculateResults(c,i,promotion,period,p.kind);
  const {rows:[n]}=await c.query("SELECT count(*)::int AS total FROM enrollments WHERE institution_id=$1 AND promotion_id=$2 AND status='Actif'",[i,promotion]);
  if(!rows.length||rows.length!==n.total)return {status:409,error:'Aucun résultat complet de promotion disponible.'};
  if(action==='jury-decision'){
   const enrollment=text(b.enrollment_id,36),outcome=text(b.outcome,12),r=rows.find(r=>r.id===enrollment);
   if(!uuid(enrollment)||!r)return {status:404,error:'Apprenant introuvable.'};
   if(!['Admis','Ajourné','retirer'].includes(outcome)||reason.length<5)return {status:400,error:'Décision et motif obligatoires.'};
   if(outcome==='Admis'&&r.outcome!=='Admis')return {status:409,error:'Admission interdite : 60 % et zéro échec requis.'};
   const sid=session?.id??(await c.query("INSERT INTO deliberation_sessions(institution_id,year_id,promotion_id,period) VALUES($1,$2,$3,$4) RETURNING id",[i,p.year_id,promotion,period])).rows[0].id;
   if(outcome==='retirer')await c.query('DELETE FROM jury_decisions WHERE institution_id=$1 AND session_id=$2 AND enrollment_id=$3',[i,sid,enrollment]);
   else await c.query('INSERT INTO jury_decisions(institution_id,session_id,enrollment_id,outcome,reason,decided_by) VALUES($1,$2,$3,$4,$5,$6) ON CONFLICT(institution_id,session_id,enrollment_id) DO UPDATE SET outcome=excluded.outcome,reason=excluded.reason,decided_by=excluded.decided_by,decided_at=clock_timestamp()',[i,sid,enrollment,outcome,reason,a.id]);
   await audit(sid+':'+enrollment+':'+outcome+':'+reason);return {status:200};
  }
  if(action!=='deliberation-close')return {status:404,error:'Action inconnue.'};
  const president=text(b.president,160),notes=text(b.notes,500);
  if(!president)return {status:400,error:'Président du jury obligatoire.'};
  if(rows.some(r=>!r.anonymous_code))return {status:409,error:'Attribuez tous les codes anonymes avant clôture.'};
  if(rows.some(r=>r.missing>0))return {status:409,error:'Complétez toutes les cotes avant clôture.'};
  const sid=session?.id??(await c.query("INSERT INTO deliberation_sessions(institution_id,year_id,promotion_id,period) VALUES($1,$2,$3,$4) RETURNING id",[i,p.year_id,promotion,period])).rows[0].id;
  const decisions=(await c.query('SELECT enrollment_id,outcome,reason FROM jury_decisions WHERE institution_id=$1 AND session_id=$2',[i,sid])).rows;
  if(decisions.some(d=>d.outcome==='Admis'&&rows.find(r=>r.id===d.enrollment_id)?.outcome!=='Admis'))return {status:409,error:'Une décision d’admission contredit les cotes actuelles. Corrigez-la.'};
  const result=rows.map(r=>{const d=decisions.find(x=>x.enrollment_id===r.id);return {...r,final:d?.outcome??r.outcome,jury_reason:d?.reason??null};});
  const revision=(session?.revision??0)+1;
  await c.query('INSERT INTO deliberation_snapshots(institution_id,session_id,revision,results,president,notes,closed_by) VALUES($1,$2,$3,$4,$5,$6,$7)',[i,sid,revision,JSON.stringify(await snapshotIdentities(c,i,promotion,result)),president,notes||null,a.id]);
  await c.query("UPDATE deliberation_sessions SET status='Cloturee',revision=$1 WHERE institution_id=$2 AND id=$3",[revision,i,sid]);await audit(sid);return {status:200};
 });
}
