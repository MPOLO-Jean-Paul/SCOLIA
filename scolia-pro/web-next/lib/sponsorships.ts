import {tx} from './db';
import type {Account} from './auth';
import {financeRoles} from './finance';
import {cashToday} from './cash';
export const sponsorshipActions=['sponsorship-create','sponsorship-end'];
const uuid=(x:unknown)=>typeof x==='string'&&/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(x);
const text=(x:unknown,max:number)=>typeof x==='string'&&x.length<=max?x.trim():'';
const cents=(s:string)=>{const [a,b='']=s.split('.');return BigInt(a)*100n+BigInt(b.padEnd(2,'0'));};
const validDate=(s:string)=>/^\d{4}-\d{2}-\d{2}$/.test(s)&&!isNaN(Date.parse(s))&&new Date(s+'T00:00:00Z').toISOString().slice(0,10)===s;
class CoverageError extends Error{constructor(message:string,public status=400){super(message);}}
const fail=(m:string,s=400):never=>{throw new CoverageError(m,s);};
export async function sponsorshipAction(action:string,b:Record<string,unknown>,a:Account):Promise<{status:number;error?:string}>{
 if(!financeRoles.includes(a.role))return {status:403,error:'Accès refusé.'};
 try{return await tx(async c=>{
  const i=a.institution_id;
  const {rows:[school]}=await c.query('SELECT whole_amounts_only FROM institutions WHERE id=$1 FOR UPDATE',[i]);
  if(action==='sponsorship-end'){
   const reason=text(b.reason,1000);if(!uuid(b.id)||!reason)fail('Motif obligatoire.');
   const {rows:[s]}=await c.query('SELECT s.id,s.active,y.closed FROM sponsorships s JOIN enrollments e ON e.institution_id=s.institution_id AND e.id=s.enrollment_id JOIN academic_years y ON y.institution_id=e.institution_id AND y.id=e.year_id WHERE s.institution_id=$1 AND s.id=$2',[i,b.id]);
   if(!s)fail('Prise en charge introuvable.',404);if(!s.active||s.closed)fail('Prise en charge terminée ou année clôturée.',409);
   await c.query('UPDATE sponsorships SET active=false,ended_at=clock_timestamp(),ended_by=$1,end_reason=$2 WHERE institution_id=$3 AND id=$4',[a.id,reason,i,s.id]);
   await c.query("INSERT INTO audit_events(institution_id,actor_id,action,subject_id) VALUES($1,$2,'sponsorship.end',$3)",[i,a.id,s.id]);return {status:200};
  }
  if(action!=='sponsorship-create')fail('Action inconnue.',404);
  const name=text(b.sponsor_name,160),reason=text(b.reason,1000),mode=text(b.mode,30),day=text(b.effective_from,10);
  if(!uuid(b.enrollment_id)||!name||!reason||!['Complete','PartielleMensuelle'].includes(mode)||!validDate(day)||day>cashToday())fail('Informations de prise en charge invalides.');
  const {rows:[en]}=await c.query('SELECT e.id,y.closed FROM enrollments e JOIN academic_years y ON y.institution_id=e.institution_id AND y.id=e.year_id WHERE e.institution_id=$1 AND e.id=$2',[i,b.enrollment_id]);
  if(!en)fail('Inscription introuvable.',404);if(en.closed)fail('Année clôturée.',409);
  const {rows:active}=await c.query('SELECT mode FROM sponsorships WHERE institution_id=$1 AND enrollment_id=$2 AND active',[i,en.id]);
  if(active.some(s=>s.mode==='Complete')||(mode==='Complete'&&active.length))fail('Une prise en charge complète ne peut se superposer à une autre.',409);
  const lines=b.lines;
  const items:{period_id:string;amount:string}[]=[];
  if(mode==='Complete'){if(lines!==undefined&&(!Array.isArray(lines)||lines.length))fail('Aucun montant requis pour une couverture complète.');}
  else{
   if(!Array.isArray(lines)||!lines.length||lines.length>12)fail('Sélectionnez les mensualités.');
   const {rows:dues}=await c.query("SELECT fee_id,remaining FROM enrollment_fee_lines WHERE institution_id=$1 AND enrollment_id=$2 AND fee_kind='Mensualite'",[i,en.id]);
   const seen=new Set<string>();
   for(const x of lines as unknown[]){if(!x||typeof x!=='object')fail('Rubrique invalide.');const l=x as Record<string,unknown>;const period=text(l.period_id,36),amount=text(l.amount,18);
    if(!uuid(period)||seen.has(period)||!/^\d{1,13}(\.\d{1,2})?$/.test(amount))fail('Mensualité ou montant invalide.');seen.add(period);
    const n=cents(amount),due=dues.find(d=>d.fee_id===period);
    if(!due||n<=0n||(school.whole_amounts_only&&n%100n!==0n))fail('Montant ou mensualité invalide.');
    if(n>cents(due.remaining))fail('La couverture dépasse le reste dû, après les versements et autres prises en charge.',409);
    items.push({period_id:period,amount});
   }
  }
  const {rows:[s]}=await c.query('INSERT INTO sponsorships(institution_id,enrollment_id,mode,sponsor_name,reason,effective_from,created_by) VALUES($1,$2,$3,$4,$5,$6,$7) RETURNING id',[i,en.id,mode,name,reason,day,a.id]);
  for(const l of items)await c.query('INSERT INTO sponsorship_lines(institution_id,sponsorship_id,period_id,amount) VALUES($1,$2,$3,$4)',[i,s.id,l.period_id,l.amount]);
  await c.query("INSERT INTO audit_events(institution_id,actor_id,action,subject_id) VALUES($1,$2,'sponsorship.create',$3)",[i,a.id,s.id]);return {status:200};
 });}catch(e){if(e instanceof CoverageError)return {status:e.status,error:e.message};throw e;}
}
