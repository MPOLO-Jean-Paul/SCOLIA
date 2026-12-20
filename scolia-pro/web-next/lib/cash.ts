import {createHash} from 'node:crypto';
import type {PoolClient} from 'pg';
import {tx} from './db';
import type {Account} from './auth';
export const cashRoles=['admin','secretary','accountant'];
export const cashActions=['expense-create','expense-cancel','cash-close'];
const text=(x:unknown,max:number)=>typeof x==='string'&&x.length<=max?x.trim():'';
const uuid=(x:unknown)=>typeof x==='string'&&/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(x);
export const cashToday=()=>new Intl.DateTimeFormat('sv-SE',{timeZone:'Africa/Lubumbashi',year:'numeric',month:'2-digit',day:'2-digit'}).format(new Date());
const dateValid=(s:string)=>/^\d{4}-\d{2}-\d{2}$/.test(s)&&!isNaN(Date.parse(s))&&new Date(s+'T00:00:00Z').toISOString().slice(0,10)===s;
const amountValid=(s:string)=>/^\d{1,13}(\.\d{1,2})?$/.test(s);
const cents=(s:string)=>{const [a,b='']=s.split('.');return BigInt(a)*100n+BigInt(b.padEnd(2,'0'));};
const money=(n:bigint)=>{const abs=n<0n?-n:n;return (n<0n?'-':'')+(abs/100n).toString()+'.'+(abs%100n).toString().padStart(2,'0');};
class CashError extends Error{constructor(message:string,public status=400){super(message);}}
const fail=(s:string,status=400):never=>{throw new CashError(s,status);};
export async function cashLastClosing(c:PoolClient,i:string):Promise<string|null>{
 const {rows:[r]}=await c.query('SELECT closing_date::text AS date FROM cash_closings WHERE institution_id=$1 ORDER BY closing_date DESC LIMIT 1',[i]);
 return r?.date??null;
}
export function cashDateLocked(last:string|null,date:string,today:string){
 return last!==null&&(date<last||(date===last&&date!==today));
}
export async function cashRefusesNew(c:PoolClient,i:string,date:string,today:string){
 return cashDateLocked(await cashLastClosing(c,i),date,today);
}
export async function cashCovers(c:PoolClient,i:string,table:'receipts'|'expenses',id:string){
 const col=table==='receipts'?'payment_date':'expense_date';
 const {rows:[r]}=await c.query('SELECT EXISTS(SELECT 1 FROM '+table+' o JOIN cash_closings cl ON cl.institution_id=o.institution_id WHERE o.institution_id=$1 AND o.id=$2 AND (o.'+col+'<cl.closing_date OR (o.'+col+'=cl.closing_date AND o.created_at<=cl.created_at))) AS covered',[i,id]);return r.covered as boolean;
}
export async function cashSituation(c:PoolClient,i:string,day:string){
 const {rows:[r]}=await c.query(`WITH last AS (SELECT closing_date,created_at,counted FROM cash_closings WHERE institution_id=$1 AND closing_date<=$2::date ORDER BY closing_date DESC LIMIT 1),
 ops AS (SELECT payment_date AS day,created_at,amount,method,'in' AS direction FROM receipts WHERE institution_id=$1 AND status='Valide' UNION ALL SELECT expense_date,created_at,amount,method,'out' FROM expenses WHERE institution_id=$1 AND status='Valide'),
 included AS (SELECT o.* FROM ops o LEFT JOIN last l ON true WHERE o.day<=$2::date AND (l.closing_date IS NULL OR o.day>l.closing_date OR (o.day=l.closing_date AND o.created_at>l.created_at)))
 SELECT coalesce((SELECT counted FROM last),0)::text AS opening,coalesce(sum(amount) FILTER(WHERE direction='in' AND method='Especes'),0)::text AS cash_in,coalesce(sum(amount) FILTER(WHERE direction='out' AND method='Especes'),0)::text AS cash_out,coalesce(sum(amount) FILTER(WHERE direction='in' AND method<>'Especes'),0)::text AS non_cash_in,coalesce(min(day),(SELECT closing_date FROM last),$2::date)::text AS period_start FROM included`,[i,day]);
 // PostgreSQL may return "0" or "0.00"; exact integer arithmetic, including negative balances.
 const expected=cents(r.opening)+cents(r.cash_in)-cents(r.cash_out);
 return {...r,expected:money(expected)};
}
export async function cashAction(action:string,b:Record<string,unknown>,a:Account):Promise<{status:number;error?:string}>{
 if(!cashRoles.includes(a.role))return {status:403,error:'Accès refusé.'};
 try{return await tx(async c=>{
  const i=a.institution_id,today=cashToday();
  const {rows:[school]}=await c.query('SELECT whole_amounts_only FROM institutions WHERE id=$1 FOR UPDATE',[i]);
  const audit=async(id:string)=>{await c.query('INSERT INTO audit_events(institution_id,actor_id,action,subject_id) VALUES($1,$2,$3,$4)',[i,a.id,action,id]);};
  if(action==='expense-cancel'){
   const reason=text(b.reason,500);if(!uuid(b.id)||reason.length<5)fail('Motif de cinq caractères minimum requis.');
   const {rows:[r]}=await c.query('SELECT e.id,e.status,y.closed FROM expenses e JOIN academic_years y ON y.institution_id=e.institution_id AND y.id=e.year_id WHERE e.institution_id=$1 AND e.id=$2',[i,b.id]);
   if(!r)fail('Dépense introuvable.',404);
   if((await c.query('SELECT slip_id FROM payroll_payments WHERE institution_id=$1 AND expense_id=$2',[i,b.id])).rowCount)fail('Dépense liée à une paie soldée : correction comptable dédiée requise.',409);
   if(r.closed||r.status==='Annule'||await cashCovers(c,i,'expenses',r.id))fail('Dépense déjà annulée ou période verrouillée.',409);
   await c.query("UPDATE expenses SET status='Annule',cancelled_at=clock_timestamp(),cancelled_by=$1,cancellation_reason=$2 WHERE institution_id=$3 AND id=$4",[a.id,reason,i,r.id]);await audit(r.id);return {status:200};
  }
  const day=text(b.date,10),amount=text(b.amount,18);
  if(!dateValid(day)||day>today||!amountValid(amount))fail('Date ou montant invalide.');
  const n=cents(amount);
  if(n>100000000000000n||(school.whole_amounts_only&&n%100n!==0n))fail('Montant hors limites ou non entier.');
  if(action==='cash-close'){
   const {rows:[last]}=await c.query('SELECT closing_date::text AS date FROM cash_closings WHERE institution_id=$1 ORDER BY closing_date DESC LIMIT 1',[i]);
   if(last&&day<=last.date)fail('Un arrêté existe déjà pour ce jour ou une date ultérieure.',409);
   const q=await cashSituation(c,i,day);
   const expected=BigInt(q.expected.replace('.','')),diff=n-expected,note=text(b.note,500);
   if(diff!==0n&&!note)fail('Expliquez l’écart de caisse.');
   const {rows:[cl]}=await c.query('INSERT INTO cash_closings(institution_id,closing_date,period_start,opening,cash_in,cash_out,expected,counted,difference,note,created_by) VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11) RETURNING id',[i,day,q.period_start,q.opening,q.cash_in,q.cash_out,q.expected,money(n),money(diff),note||null,a.id]);await audit(cl.id);return {status:200};
  }
  if(action!=='expense-create')fail('Action inconnue.',404);
  const category=text(b.category,80),beneficiary=text(b.beneficiary,160),description=text(b.description,500),method=text(b.method,20),reference=text(b.reference,160);
  if(!category||!beneficiary||!description||n<=0n||!uuid(b.idempotency_key)||!['Especes','MobileMoney','Cheque'].includes(method)||(method!=='Especes'&&!reference))fail('Dépense incomplète ou invalide.');
  const hash=createHash('sha256').update(JSON.stringify([day,money(n),category,beneficiary,description,method,reference])).digest('hex');
  const {rows:[old]}=await c.query('SELECT status,request_hash FROM expenses WHERE institution_id=$1 AND idempotency_key=$2',[i,b.idempotency_key]);
  if(old){if(old.request_hash!==hash||old.status!=='Valide')fail('Référence déjà utilisée.',409);return {status:200};}
  if(await cashRefusesNew(c,i,day,today))fail('Période de caisse verrouillée.',409);
  const {rows:[year]}=await c.query('SELECT id,closed,extract(year FROM start_date)::int AS calendar_year FROM academic_years WHERE institution_id=$1 AND ((start_date<=$2::date AND end_date>=$2::date) OR is_current) ORDER BY (start_date<=$2::date AND end_date>=$2::date) DESC,is_current DESC,start_date DESC LIMIT 1',[i,day]);
  if(!year||year.closed)fail('Année scolaire absente ou clôturée.',409);
  if(method==='Especes'){for(const d of new Set([day,today])){const q=await cashSituation(c,i,d);if(n>BigInt(q.expected.replace('.','')))fail('Espèces disponibles insuffisantes.',409);}}
  const {rows:[seq]}=await c.query('INSERT INTO expense_counters(institution_id,calendar_year,last_number) VALUES($1,$2,1) ON CONFLICT(institution_id,calendar_year) DO UPDATE SET last_number=expense_counters.last_number+1 RETURNING last_number',[i,year.calendar_year]);
  const number='DP-'+year.calendar_year+'-'+String(seq.last_number).padStart(6,'0');
  const {rows:[e]}=await c.query('INSERT INTO expenses(institution_id,year_id,number,expense_date,category,beneficiary,description,amount,method,reference,created_by,idempotency_key,request_hash) VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13) RETURNING id',[i,year.id,number,day,category,beneficiary,description,money(n),method,reference||null,a.id,b.idempotency_key,hash]);await audit(e.id);return {status:200};
 });}catch(e){if(e instanceof CashError)return {status:e.status,error:e.message};if((e as {code?:string}).code==='23505')return {status:409,error:'Opération déjà enregistrée.'};throw e;}
}
