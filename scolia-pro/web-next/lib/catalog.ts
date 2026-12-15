import {tx} from './db';
import type {Account} from './auth';
import type {PoolClient} from 'pg';
export const catalogActions=['school-update','year-create','year-current','section-create','promotion-create','fee-create'];
const str=(v:unknown,max=120)=>typeof v==='string'&&v.length<=max?v.trim():'';
const uuid=(v:unknown)=>/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(str(v,36));
const integer=(v:unknown,min:number,max:number)=>/^\d+$/.test(str(v,8))&&Number(v)>=min&&Number(v)<=max;
const amount=(v:unknown)=>/^\d{1,14}(\.\d{1,2})?$/.test(str(v,17));
const date=(v:unknown)=>{const x=str(v,10);if(!/^\d{4}-\d{2}-\d{2}$/.test(x))return false;const d=new Date(x+'T00:00:00Z');return !Number.isNaN(d.valueOf())&&d.toISOString().slice(0,10)===x;};
class CatalogError extends Error{constructor(message:string,public status=400){super(message);}}
const fail=(message:string,status=400):never=>{throw new CatalogError(message,status);};
export async function catalogAction(action:string,b:Record<string,unknown>,a:Account):Promise<{status:number;error?:string}>{
 if(!['admin','secretary'].includes(a.role))return {status:403,error:'Accès refusé.'};
 try{
 await tx(async c=>{
  const i=a.institution_id;
  await c.query('SELECT id FROM institutions WHERE id=$1 FOR UPDATE',[i]);
  const audit=async(subject:string)=>{await c.query('INSERT INTO audit_events(institution_id,actor_id,action,subject_id) VALUES($1,$2,$3,$4)',[i,a.id,action,subject]);};
  if(action==='school-update'){
   const name=str(b.name),short=str(b.short_name,30),address=str(b.address,240),city=str(b.city),phone=str(b.phone,30),currency=str(b.currency_code,3).toUpperCase(),symbol=str(b.currency_symbol,10);
   if(!name||!symbol||!(/^[A-Z]{3}$/).test(currency))fail('Nom et monnaie ISO valides requis.');
   await c.query('UPDATE institutions SET name=$1,short_name=$2,address=$3,city=$4,phone=$5,currency_code=$6,currency_symbol=$7 WHERE id=$8',[name,short,address,city,phone,currency,symbol,i]);await audit(i);return;
  }
  if(action==='year-create'){
   const label=str(b.label,9),m=str(b.start_month,2),n=str(b.month_count,2),day=str(b.due_day,2);
   if(!/^\d{4}-\d{4}$/.test(label)||Number(label.slice(5))!==Number(label.slice(0,4))+1||Number(label.slice(0,4))<1900||Number(label.slice(0,4))>2200||!integer(m,1,12)||!integer(n,1,12)||!integer(day,1,28))fail('Année ou paramètres du calendrier invalides.');
   const {rows:[y]}=await c.query("INSERT INTO academic_years(institution_id,label,start_date,end_date,month_count,due_day) VALUES($1,$2,make_date($3,$4,1),(make_date($3,$4,1)+$5::int*interval '1 month'-interval '1 day')::date,$5,$6) RETURNING id",[i,label,Number(label.slice(0,4)),Number(m),Number(n),Number(day)]);
   await c.query("INSERT INTO billing_periods(institution_id,year_id,month_start,due_date) SELECT institution_id,id,(start_date+k*interval '1 month')::date,(start_date+(k+1)*interval '1 month'+(due_day-1)*interval '1 day')::date FROM academic_years CROSS JOIN generate_series(0,month_count-1) k WHERE institution_id=$1 AND id=$2",[i,y.id]);
   await audit(y.id);return;
  }
  if(action==='year-current'){
   if(!uuid(b.id))fail('Année invalide.');const {rowCount}=await c.query('SELECT id FROM academic_years WHERE institution_id=$1 AND id=$2 AND NOT closed',[i,b.id]);if(!rowCount)fail('Année introuvable ou clôturée.',404);
   await c.query('UPDATE academic_years SET is_current=false WHERE institution_id=$1 AND is_current',[i]);await c.query('UPDATE academic_years SET is_current=true WHERE institution_id=$1 AND id=$2',[i,b.id]);await audit(String(b.id));return;
  }
  if(action==='section-create'){
   const code=str(b.code,20).toUpperCase(),name=str(b.name);if(!/^[A-Z0-9_-]{1,20}$/.test(code)||!name)fail('Code et nom de section requis.');
   const {rows:[x]}=await c.query('INSERT INTO sections(institution_id,code,name) VALUES($1,$2,$3) RETURNING id',[i,code,name]);await audit(x.id);return;
  }
  if(action==='promotion-create'){
   const code=str(b.code,4).toUpperCase(),name=str(b.name),section=str(b.section_id,36),capacity=str(b.capacity,8),next=str(b.next_code,4).toUpperCase();
   if(!uuid(b.year_id)||!name||!(/^[A-Z0-9]{1,4}$/).test(code)||!integer(b.level,1,99)||!amount(b.monthly_fee)||(section&&!uuid(section))||(capacity&&!integer(capacity,1,100000))||(next&&!/^[A-Z0-9]{1,4}$/.test(next)))fail('Promotion ou tarif invalide.');
   if(!(await c.query('SELECT id FROM academic_years WHERE institution_id=$1 AND id=$2 AND NOT closed',[i,b.year_id])).rowCount)fail('Année introuvable.',404);
   if(section&&!(await c.query('SELECT id FROM sections WHERE institution_id=$1 AND id=$2 AND active',[i,section])).rowCount)fail('Section introuvable.',404);
   const {rows:[x]}=await c.query('INSERT INTO promotions(institution_id,year_id,section_id,code,name,level,capacity,monthly_fee,next_promotion_code) VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9) RETURNING id',[i,b.year_id,section||null,code,name,Number(b.level),capacity?Number(capacity):null,b.monthly_fee,next||null]);await audit(x.id);return;
  }
  if(action==='fee-create'){
   const kind=str(b.kind,20),label=str(b.label);if(!uuid(b.promotion_id)||!['Inscription','Examen','Autre'].includes(kind)||!label||!amount(b.amount)||!date(b.due_date))fail('Frais ou date invalide.');
   if(!(await c.query('SELECT p.id FROM promotions p JOIN academic_years y ON y.institution_id=p.institution_id AND y.id=p.year_id WHERE p.institution_id=$1 AND p.id=$2 AND NOT y.closed',[i,b.promotion_id])).rowCount)fail('Promotion introuvable.',404);
   const {rows:[x]}=await c.query('INSERT INTO promotion_fees(institution_id,promotion_id,kind,label,amount,due_date) VALUES($1,$2,$3,$4,$5,$6) RETURNING id',[i,b.promotion_id,kind,label,b.amount,b.due_date]);await audit(x.id);return;
  }
  fail('Action inconnue.',404);
 });return {status:200};
 }catch(e){if(e instanceof CatalogError)return {status:e.status,error:e.message};if((e as {code?:string}).code==='23505')return {status:409,error:'Un élément avec ce code existe déjà.'};throw e;}
}
