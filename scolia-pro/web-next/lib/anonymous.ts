import {randomInt} from 'node:crypto';
import {tx} from './db';
import type {Account} from './auth';
const letters='ABCDEFGHJKLMNPQRSTUVWXYZ',digits='0123456789';
const generate=()=>Array.from('LDDLDL',c=>{const alphabet=c==='L'?letters:digits;return alphabet[randomInt(alphabet.length)];}).join('');
const validId=(x:unknown)=>typeof x==='string'&&/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(x);
export async function assignCode(b:Record<string,unknown>,a:Account):Promise<{status:number;error?:string}>{
 if(!['admin','secretary'].includes(a.role))return {status:403,error:'Accès refusé.'};
 if(!validId(b.enrollment_id)||!['generate','official'].includes(String(b.mode)))return {status:400,error:'Inscription ou mode invalide.'};
 const official=typeof b.official_code==='string'&&b.official_code.length<=64?b.official_code.normalize('NFD').replace(/\p{M}/gu,'').replace(/\s/g,'').toUpperCase():'';
 if(b.mode==='official'&&!/^[A-Z0-9][A-Z0-9-]{2,14}[A-Z0-9]$/.test(official))return {status:400,error:'Code officiel invalide : 4 à 16 caractères.'};
 try{return await tx(async c=>{
  const i=a.institution_id;await c.query('SELECT id FROM institutions WHERE id=$1 FOR UPDATE',[i]);
  const {rows:[e]}=await c.query('SELECT e.id,e.year_id,e.anonymous_code FROM enrollments e JOIN academic_years y ON y.institution_id=e.institution_id AND y.id=e.year_id WHERE e.institution_id=$1 AND e.id=$2 AND NOT y.closed',[i,b.enrollment_id]);
  if(!e)return {status:404,error:'Inscription introuvable ou année clôturée.'};
  if(e.anonymous_code)return {status:409,error:'Un code est déjà attribué. Sa modification nécessite une procédure de correction dédiée.'};
  let code=official;
  if(b.mode==='generate'){
   const {rows}=await c.query('SELECT anonymous_code FROM enrollments WHERE institution_id=$1 AND year_id=$2 AND anonymous_code IS NOT NULL',[i,e.year_id]);
   const taken=new Set(rows.map(r=>r.anonymous_code));code='';
   for(let j=0;j<10000;j++){const candidate=generate();if(!taken.has(candidate)){code=candidate;break;}}
   if(!code)return {status:409,error:'Impossible de générer un code libre.'};
  }
  await c.query('UPDATE enrollments SET anonymous_code=$1,anonymous_assigned_at=now() WHERE institution_id=$2 AND id=$3',[code,i,e.id]);
  await c.query("INSERT INTO audit_events(institution_id,actor_id,action,subject_id) VALUES($1,$2,'anonymous.assign',$3)",[i,a.id,e.id]);
  return {status:200};
 });}catch(e){if((e as {code?:string}).code==='23505')return {status:409,error:'Ce code est déjà utilisé dans cette année.'};throw e;}
}
