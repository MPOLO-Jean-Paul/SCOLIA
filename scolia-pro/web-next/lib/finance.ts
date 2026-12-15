import {randomInt,createHash} from 'node:crypto';
import {tx} from './db';
import {cashRefusesNew,cashCovers,cashSituation,cashToday} from './cash';
import type {Account} from './auth';
export const financeRoles=['admin','secretary','accountant'];
const uuid=(x:unknown)=>typeof x==='string'&&/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(x);
const str=(v:unknown,max:number)=>typeof v==='string'&&v.length<=max?v.trim():'';
const today=()=>new Intl.DateTimeFormat('sv-SE',{timeZone:'Africa/Lubumbashi',year:'numeric',month:'2-digit',day:'2-digit'}).format(new Date());
const validDate=(s:string)=>/^\d{4}-\d{2}-\d{2}$/.test(s)&&!isNaN(Date.parse(s))&&new Date(s+'T00:00:00Z').toISOString().slice(0,10)===s;
const parse=(s:string)=>{const [a,b='']=s.split('.');return BigInt(a)*100n+BigInt(b.padEnd(2,'0'));};
const fmt=(n:bigint)=>(n/100n).toString()+'.'+(n%100n).toString().padStart(2,'0');
class PaymentError extends Error{constructor(message:string,public status=400){super(message);}}
const fail=(message:string,status=400):never=>{throw new PaymentError(message,status);};
export async function collectPayment(b:Record<string,unknown>,a:Account):Promise<{status:number;error?:string;receipt?:string}>{
 if(!financeRoles.includes(a.role))return {status:403,error:'Accès refusé.'};
 const amount=str(b.amount,18),date=str(b.date,10),method=str(b.method,20),reference=str(b.reference,160);
 if(!uuid(b.enrollment_id)||!uuid(b.idempotency_key)||!/^\d{1,13}(\.\d{1,2})?$/.test(amount)||!validDate(date)||date>today()||!['Especes','MobileMoney','Cheque'].includes(method)||(method!=='Especes'&&!reference))return {status:400,error:'Vérifiez le montant, la date, le mode et la référence.'};
 if(!Array.isArray(b.items)||!b.items.length||b.items.length>100||b.items.some(x=>typeof x!=='string'||! /^(Mensualite|Ponctuel):[0-9a-f-]{36}$/i.test(x)))return {status:400,error:'Choisissez les rubriques à régler.'};
 const keys=(b.items as string[]).slice().sort();if(new Set(keys).size!==keys.length)return {status:400,error:'Rubrique en double.'};
 const total=parse(amount);if(total<=0n||total>100000000000000n)return {status:400,error:'Montant hors limites.'};
 const hash=createHash('sha256').update(JSON.stringify([b.enrollment_id,keys,fmt(total),date,method,reference])).digest('hex');
 try{return await tx(async c=>{
  const i=a.institution_id;
  const {rows:[school]}=await c.query('SELECT name,currency_code,currency_symbol,whole_amounts_only FROM institutions WHERE id=$1 FOR UPDATE',[i]);
  if(school.whole_amounts_only&&total%100n!==0n)fail('Le montant doit être entier.');
  const {rows:[existing]}=await c.query('SELECT id,request_hash,status FROM receipts WHERE institution_id=$1 AND idempotency_key=$2',[i,b.idempotency_key]);
  if(existing){if(existing.request_hash!==hash||existing.status!=='Valide')fail('Référence déjà utilisée pour une autre opération.',409);return {status:200,receipt:existing.id};}
  if(await cashRefusesNew(c,i,date,today()))fail('Période de caisse verrouillée.',409);
  const {rows:[en]}=await c.query("SELECT e.id,e.anonymous_code,e.status,y.label,y.closed,extract(year FROM y.start_date)::int AS calendar_year,p.code,l.nom,l.postnom,l.prenom,l.guardian_name,l.guardian_phone FROM enrollments e JOIN academic_years y ON y.institution_id=e.institution_id AND y.id=e.year_id JOIN promotions p ON p.institution_id=e.institution_id AND p.id=e.promotion_id JOIN learners l ON l.institution_id=e.institution_id AND l.id=e.learner_id WHERE e.institution_id=$1 AND e.id=$2",[i,b.enrollment_id]);
  if(!en)fail('Inscription introuvable.',404);
  if(en.closed)fail('Année clôturée.',409);
  const {rows:all}=await c.query('SELECT fee_kind,fee_id,label,due_date::text,remaining FROM enrollment_fee_lines WHERE institution_id=$1 AND enrollment_id=$2 ORDER BY due_date,fee_kind,fee_id',[i,en.id]);
  const chosen=all.filter(l=>keys.includes(l.fee_kind+':'+l.fee_id));
  if(chosen.length!==keys.length||chosen.some(l=>parse(l.remaining)<=0n))fail('Rubrique inconnue ou déjà soldée.',409);
  const max=chosen.reduce((n,l)=>n+parse(l.remaining),0n);
  if(total>max)fail('Le montant dépasse le solde des rubriques choisies.',409);
  let left=total;const allocations:{kind:string;id:string;label:string;amount:string}[]=[];
  for(const l of chosen){if(left<=0n)break;const remaining=parse(l.remaining),part=left<remaining?left:remaining;allocations.push({kind:l.fee_kind,id:l.fee_id,label:l.label,amount:fmt(part)});left-=part;}
  const {rows:[seq]}=await c.query('INSERT INTO receipt_counters(institution_id,calendar_year,last_number) VALUES($1,$2,1) ON CONFLICT(institution_id,calendar_year) DO UPDATE SET last_number=receipt_counters.last_number+1 RETURNING last_number',[i,en.calendar_year]);
  const number='RC-'+en.calendar_year+'-'+String(seq.last_number).padStart(6,'0');
  const alphabet='0123456789ABCDEFGHJKMNPQRSTVWXYZ';
  const code=Array.from({length:10},()=>alphabet[randomInt(alphabet.length)]).join('');
  const snapshot={institution:school.name,currency:school.currency_code,symbol:school.currency_symbol,learner:[en.nom,en.postnom,en.prenom].join(' '),anonymous_code:en.anonymous_code,promotion:en.code,year:en.label,cashier:a.name,payer:en.guardian_name,payer_phone:en.guardian_phone,allocations,balance_after:fmt(all.reduce((n,l)=>n+parse(l.remaining),0n)-total)};
  const {rows:[r]}=await c.query('INSERT INTO receipts(institution_id,enrollment_id,number,verification_code,payment_date,amount,method,reference,created_by,idempotency_key,request_hash,snapshot) VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12) RETURNING id',[i,en.id,number,code,date,fmt(total),method,reference||null,a.id,b.idempotency_key,hash,JSON.stringify(snapshot)]);
  for(const l of allocations)await c.query('INSERT INTO receipt_allocations(institution_id,enrollment_id,receipt_id,fee_kind,fee_id,amount) VALUES($1,$2,$3,$4,$5,$6)',[i,en.id,r.id,l.kind,l.id,l.amount]);
  await c.query("INSERT INTO audit_events(institution_id,actor_id,action,subject_id) VALUES($1,$2,'payment.collect',$3)",[i,a.id,r.id]);
  return {status:200,receipt:r.id};
 });}catch(e){if(e instanceof PaymentError)return {status:e.status,error:e.message};if((e as {code?:string}).code==='23505')return {status:409,error:'Conflit d’enregistrement, réessayez avec la même référence.'};throw e;}
}

export async function cancelPayment(b:Record<string,unknown>,a:Account):Promise<{status:number;error?:string}>{
 if(!financeRoles.includes(a.role))return {status:403,error:'Accès refusé.'};
 const reason=str(b.reason,500);if(!uuid(b.receipt_id)||reason.length<5)return {status:400,error:'Reçu et motif d’annulation (5 caractères minimum) requis.'};
 return tx(async c=>{
  const i=a.institution_id;
  await c.query('SELECT id FROM institutions WHERE id=$1 FOR UPDATE',[i]);
  const {rows:[r]}=await c.query('SELECT r.id,r.status,r.method,r.amount,r.payment_date::text AS date,y.closed FROM receipts r JOIN enrollments e ON e.institution_id=r.institution_id AND e.id=r.enrollment_id JOIN academic_years y ON y.institution_id=e.institution_id AND y.id=e.year_id WHERE r.institution_id=$1 AND r.id=$2 FOR UPDATE OF r',[i,b.receipt_id]);
  if(!r)return {status:404,error:'Reçu introuvable.'};
  if(r.closed)return {status:409,error:'Annulation interdite : année clôturée.'};
  if(r.status==='Annule')return {status:409,error:'Ce reçu est déjà annulé.'};
  if(await cashCovers(c,i,'receipts',r.id))return {status:409,error:'Ce reçu appartient à une période de caisse arrêtée.'};
  if(r.method==='Especes'){for(const day of new Set([r.date,cashToday()])){const q=await cashSituation(c,i,day);if(BigInt(q.expected.replace('.',''))<parse(r.amount))return {status:409,error:'Espèces insuffisantes pour annuler ce reçu.'};}}
  await c.query("UPDATE receipts SET status='Annule',cancelled_at=now(),cancelled_by=$1,cancellation_reason=$2 WHERE institution_id=$3 AND id=$4",[a.id,reason,i,r.id]);
  await c.query("INSERT INTO audit_events(institution_id,actor_id,action,subject_id) VALUES($1,$2,'payment.cancel',$3)",[i,a.id,r.id]);
  return {status:200};
 });
}
