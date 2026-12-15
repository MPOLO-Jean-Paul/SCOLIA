import {tx} from './db';
import {cashToday,cashRefusesNew,cashSituation} from './cash';
import {verifyPassword,digest,type Account} from './auth';
const uuid=(x:unknown)=>typeof x==='string'&&/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(x);
const text=(x:unknown,max:number)=>typeof x==='string'&&x.length<=max?x.trim():'';
export async function recordPayrollPayment(b:Record<string,unknown>,a:Account):Promise<{status:number;error?:string}>{
 if(!['admin','accountant'].includes(a.role))return {status:403,error:'Accès refusé.'};
 const id=b.slip_id,method=text(b.method,20),reference=text(b.reference,160);
 if(!uuid(id)||!['Especes','MobileMoney','Cheque','SansVersement'].includes(method)||b.confirm!=='yes'||(['MobileMoney','Cheque'].includes(method)&&!reference))return {status:400,error:'Mode, confirmation du versement et référence requis.'};
 return tx(async c=>{
 const i=a.institution_id,today=cashToday();
 const {rows:[school]}=await c.query('SELECT currency_code,currency_symbol,whole_amounts_only FROM institutions WHERE id=$1 FOR UPDATE',[i]);
 const {rows:[slip]}=await c.query('SELECT * FROM payroll_slips WHERE institution_id=$1 AND id=$2',[i,id]);
 if(!slip)return {status:404,error:'Bulletin introuvable.'};
 if(slip.status!=='Valide')return {status:409,error:'Validez d’abord le bulletin.'};
 if((await c.query('SELECT slip_id FROM payroll_payments WHERE institution_id=$1 AND slip_id=$2',[i,id])).rowCount)return {status:409,error:'Ce bulletin est déjà soldé.'};
 const net=BigInt(slip.net.replace('.',''));
 if((net===0n)!==(method==='SansVersement'))return {status:400,error:'Le mode sans versement est réservé à un net nul.'};
 if(slip.currency_code!==school.currency_code||slip.currency_symbol!==school.currency_symbol||(school.whole_amounts_only&&net%100n!==0n))return {status:409,error:'Devise ou règle monétaire modifiée : rapprochement administratif requis.'};
 const password=typeof b.password==='string'&&b.password.length<=128?b.password:'',key=digest('payroll-payment|'+i+'|'+a.id);
 const {rows:[lim]}=await c.query("INSERT INTO login_limits(key,window_start,attempts) VALUES($1,now(),1) ON CONFLICT(key) DO UPDATE SET attempts=CASE WHEN login_limits.window_start<now()-interval '15 minutes' THEN 1 ELSE login_limits.attempts+1 END,window_start=CASE WHEN login_limits.window_start<now()-interval '15 minutes' THEN now() ELSE login_limits.window_start END RETURNING attempts",[key]);
 if(lim.attempts>5)return {status:429,error:'Réessayez dans 15 minutes.'};
 const {rows:[actor]}=await c.query("SELECT password_hash FROM accounts WHERE institution_id=$1 AND id=$2 AND active AND role IN ('admin','accountant')",[i,a.id]);
 if(!actor||!password||!await verifyPassword(password,actor.password_hash))return {status:403,error:'Mot de passe incorrect.'};
 await c.query('DELETE FROM login_limits WHERE key=$1',[key]);
 let expenseId:string|null=null;
 if(net>0n){
  if(await cashRefusesNew(c,i,today,today))return {status:409,error:'Période de caisse verrouillée.'};
  const {rows:[year]}=await c.query('SELECT id,closed,extract(year FROM start_date)::int AS calendar_year FROM academic_years WHERE institution_id=$1 AND ((start_date<=$2::date AND end_date>=$2::date) OR is_current) ORDER BY (start_date<=$2::date AND end_date>=$2::date) DESC,is_current DESC,start_date DESC LIMIT 1',[i,today]);
  if(!year||year.closed)return {status:409,error:'Année comptable absente ou clôturée.'};
  if(method==='Especes'){
   const balance=await cashSituation(c,i,today);
   if(net>BigInt(balance.expected.replace('.','')))return {status:409,error:'Espèces disponibles insuffisantes.'};
  }
  const {rows:[seq]}=await c.query('INSERT INTO expense_counters(institution_id,calendar_year,last_number) VALUES($1,$2,1) ON CONFLICT(institution_id,calendar_year) DO UPDATE SET last_number=expense_counters.last_number+1 RETURNING last_number',[i,year.calendar_year]);
  const number='DP-'+year.calendar_year+'-'+String(seq.last_number).padStart(6,'0');
  // A generic beneficiary protects individual salary identity in the cash journal.
  const {rows:[expense]}=await c.query("INSERT INTO expenses(institution_id,year_id,number,expense_date,category,beneficiary,description,amount,method,reference,created_by,idempotency_key,request_hash) VALUES($1,$2,$3,$4,'Salaires','Personnel','Versement de paie validé',$5,$6,$7,$8,gen_random_uuid(),$9) RETURNING id",[i,year.id,number,today,slip.net,method,reference||null,a.id,digest('payroll|'+id)]);
  expenseId=expense.id;
  await c.query("INSERT INTO audit_events(institution_id,actor_id,action,subject_id) VALUES($1,$2,'expense-create',$3)",[i,a.id,expenseId]);
 }
 await c.query('INSERT INTO payroll_payments(institution_id,slip_id,expense_id,paid_on,amount,method,reference,recorded_by) VALUES($1,$2,$3,$4,$5,$6,$7,$8)',[i,id,expenseId,today,slip.net,method,reference||null,a.id]);
 await c.query("INSERT INTO audit_events(institution_id,actor_id,action,subject_id) VALUES($1,$2,'payroll-payment',$3)",[i,a.id,id]);
 return {status:200};
 });
}
