import {tx} from './db';
import {verifyPassword,digest,type Account} from './auth';
import {staffDays} from './staff-attendance';
import {cashToday} from './cash';
import type {PoolClient} from 'pg';
export const payrollActions=['payroll-calendar','payroll-draft','payroll-approve'];
const uuid=(x:unknown)=>typeof x==='string'&&/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(x);
const text=(x:unknown,max:number)=>typeof x==='string'&&x.length<=max?x.trim():'';
export function monthBounds(x:unknown){
 if(typeof x!=='string'||!/^20\d{2}-(0[1-9]|1[0-2])$/.test(x))return null;
 const [y,m]=x.split('-').map(Number),last=new Date(Date.UTC(y,m,0)).getUTCDate();
 return {start:x+'-01',end:x+'-'+String(last).padStart(2,'0'),last};
}
function cents(x:unknown,whole:boolean):bigint|null{
 if(typeof x!=='string'||!/^\d{1,13}(\.\d{1,2})?$/.test(x))return null;
 const [a,b='']=x.split('.'),n=BigInt(a)*100n+BigInt(b.padEnd(2,'0'));
 return n<=100000000000000n&&(!whole||n%100n===0n)?n:null;
}
export async function payrollEvidence(c:PoolClient,i:string,staff:string,month:string,days:number[]){
 const bounds=monthBounds(month);if(!bounds)throw Error('Invalid month');
 const rows=await staffDays(c,i,staff,bounds.start,bounds.end);
 const {rows:[member]}=await c.query('SELECT hire_date::text,exit_date::text,active FROM staff_members WHERE institution_id=$1 AND id=$2',[i,staff]);
 const today=cashToday();
 return rows.filter(r=>days.includes(Number(r.day.slice(-2)))&&r.day>=member.hire_date&&(!member.exit_date||r.day<=member.exit_date)).map(r=>({...r,status:r.status==='SansObjet'&&member.active&&r.day<today?(r.justification_id?'Justifie':'Absent'):r.status}));
}
export async function payrollAction(action:string,b:Record<string,unknown>,a:Account):Promise<{status:number;error?:string}>{
 if(!['admin','accountant'].includes(a.role))return {status:403,error:'Accès paie refusé.'};
 if(action!=='payroll-draft'&&a.role!=='admin')return {status:403,error:'Validation réservée à l’administrateur.'};
 const month=text(b.month,7),bounds=monthBounds(month);
 if(!bounds||bounds.start>cashToday())return {status:400,error:'Mois invalide ou futur.'};
 return tx(async c=>{
 const i=a.institution_id;
 const {rows:[school]}=await c.query('SELECT whole_amounts_only,currency_code,currency_symbol FROM institutions WHERE id=$1 FOR UPDATE',[i]);
 const audit=async(id:string)=>{await c.query('INSERT INTO audit_events(institution_id,actor_id,action,subject_id) VALUES($1,$2,$3,$4)',[i,a.id,action,id]);};
 const {rows:[calendar]}=await c.query('SELECT working_days FROM payroll_calendars WHERE institution_id=$1 AND month=$2',[i,bounds.start]);
 if(action==='payroll-calendar'){
  const raw=text(b.days,128),parts=raw.split(/[ ,;]+/).filter(Boolean),days=parts.map(Number);
  if(!parts.length||parts.some(p=>!/^\d{1,2}$/.test(p))||days.some(d=>d<1||d>bounds.last)||new Set(days).size!==days.length||b.confirm!=='yes')return {status:400,error:'Indiquez et confirmez les jours réellement ouvrables, sans doublons.'};
  if((await c.query("SELECT id FROM payroll_slips WHERE institution_id=$1 AND month=$2 AND status='Valide' LIMIT 1",[i,bounds.start])).rowCount)return {status:409,error:'Calendrier figé par un bulletin validé.'};
  await c.query('INSERT INTO payroll_calendars(institution_id,month,working_days,confirmed_by) VALUES($1,$2,$3,$4) ON CONFLICT(institution_id,month) DO UPDATE SET working_days=excluded.working_days,confirmed_by=excluded.confirmed_by,confirmed_at=clock_timestamp()',[i,bounds.start,days.sort((a,b)=>a-b),a.id]);
  // Invalidate stale drafts when the underlying calendar changes.
  await c.query("UPDATE payroll_slips SET version=version+1 WHERE institution_id=$1 AND month=$2 AND status='Brouillon'",[i,bounds.start]);await audit(month);return {status:200};
 }
 if(!calendar)return {status:409,error:'Calendrier mensuel confirmé requis.'};
 const staff=text(b.staff_id,36);
 if(!uuid(staff))return {status:400,error:'Membre invalide.'};
 const {rows:[member]}=await c.query("SELECT id,concat_ws(' ',nom,postnom,prenom) AS name,function,hire_date::text,exit_date::text,active FROM staff_members WHERE institution_id=$1 AND id=$2",[i,staff]);
 if(!member)return {status:404,error:'Membre introuvable.'};
 if(!calendar.working_days.some((d:number)=>{const day=month+'-'+String(d).padStart(2,'0');return day>=member.hire_date&&(!member.exit_date||day<=member.exit_date);}))return {status:409,error:'Aucun jour ouvrable dans la période d’activité.'};
 const {rows:[old]}=await c.query('SELECT * FROM payroll_slips WHERE institution_id=$1 AND staff_id=$2 AND month=$3',[i,staff,bounds.start]);
 if(old?.status==='Valide')return {status:409,error:'Bulletin validé et figé.'};
 if(!/^\d{1,9}$/.test(String(b.version))||Number(b.version)!==(old?.version??0))return {status:409,error:'Bulletin modifié ailleurs. Rechargez.'};
 if(action==='payroll-draft'){
  const amounts=[b.base,b.allowances,b.deductions,b.advances].map(v=>cents(v,school.whole_amounts_only));
  if(amounts.some(v=>v===null))return {status:400,error:'Montants invalides pour la devise de l’établissement.'};
  const [base,allowances,deductions,advances]=amounts as bigint[],net=base+allowances-deductions-advances,reason=text(b.reason,500);
  if(base<=0n||net<0n||net>100000000000000n||((deductions>0n||advances>0n)&&reason.length<5))return {status:400,error:'Salaire, net ou justification des retenues/avances invalide.'};
  const {rows:[slip]}=await c.query(`INSERT INTO payroll_slips(institution_id,staff_id,month,currency_code,currency_symbol,base,allowances,deductions,advances,adjustment_reason,prepared_by)
 VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11)
 ON CONFLICT(institution_id,staff_id,month) DO UPDATE SET base=excluded.base,allowances=excluded.allowances,deductions=excluded.deductions,advances=excluded.advances,adjustment_reason=excluded.adjustment_reason,currency_code=excluded.currency_code,currency_symbol=excluded.currency_symbol,prepared_by=excluded.prepared_by,prepared_at=clock_timestamp(),version=payroll_slips.version+1 RETURNING id`,[i,staff,bounds.start,school.currency_code,school.currency_symbol,b.base,b.allowances,b.deductions,b.advances,reason||null,a.id]);await audit(slip.id);return {status:200};
 }
 if(action!=='payroll-approve'||!old)return {status:404,error:'Brouillon introuvable.'};
 if(bounds.end>=cashToday())return {status:409,error:'Attendez la fin du mois avant validation définitive.'};
 if(b.confirm!=='yes')return {status:400,error:'Confirmez le contrôle du calendrier, des présences et des montants.'};
 if(old.currency_code!==school.currency_code||old.currency_symbol!==school.currency_symbol||[old.base,old.allowances,old.deductions,old.advances].some(v=>cents(v,school.whole_amounts_only)===null))return {status:409,error:'La devise ou la règle monétaire a changé. Repréparez le bulletin.'};
 const password=typeof b.password==='string'&&b.password.length<=128?b.password:'',key=digest('payroll-confirm|'+i+'|'+a.id);
 const {rows:[lim]}=await c.query("INSERT INTO login_limits(key,window_start,attempts) VALUES($1,now(),1) ON CONFLICT(key) DO UPDATE SET attempts=CASE WHEN login_limits.window_start<now()-interval '15 minutes' THEN 1 ELSE login_limits.attempts+1 END,window_start=CASE WHEN login_limits.window_start<now()-interval '15 minutes' THEN now() ELSE login_limits.window_start END RETURNING attempts",[key]);
 if(lim.attempts>5)return {status:429,error:'Réessayez dans 15 minutes.'};
 const {rows:[actor]}=await c.query("SELECT password_hash FROM accounts WHERE institution_id=$1 AND id=$2 AND active AND role='admin'",[i,a.id]);
 if(!actor||!password||!await verifyPassword(password,actor.password_hash))return {status:403,error:'Mot de passe incorrect.'};
 await c.query('DELETE FROM login_limits WHERE key=$1',[key]);
 const evidence=await payrollEvidence(c,i,staff,month,calendar.working_days);
 await c.query("UPDATE payroll_slips SET status='Valide',approved_by=$1,approved_at=clock_timestamp(),snapshot=$2,version=version+1 WHERE institution_id=$3 AND id=$4",[a.id,JSON.stringify({name:member.name,function:member.function,calendar:calendar.working_days,attendance:evidence,base:old.base,allowances:old.allowances,deductions:old.deductions,advances:old.advances,net:old.net,reason:old.adjustment_reason}),i,old.id]);await audit(old.id);return {status:200};
 });
}
