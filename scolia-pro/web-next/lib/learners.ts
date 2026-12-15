import {tx} from './db';
import {periodLocked} from './deliberations';
import type {Account} from './auth';
export const learnerActions=['learner','learner-update','learner-reenroll'];
const str=(x:unknown,max=120)=>typeof x==='string'&&x.length<=max?x.trim().normalize('NFC'):'';
const uuid=(x:unknown)=>/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(str(x,36));
const nameOk=(s:string)=>/^[\p{L}\p{M}][\p{L}\p{M} '\u2019-]*$/u.test(s);
const today=()=>new Intl.DateTimeFormat('sv-SE',{timeZone:'Africa/Lubumbashi',year:'numeric',month:'2-digit',day:'2-digit'}).format(new Date());
function validDate(s:string){if(!/^\d{4}-\d{2}-\d{2}$/.test(s))return false;const d=new Date(s+'T00:00:00Z');return !isNaN(d.valueOf())&&d.toISOString().slice(0,10)===s;}
class LearnerError extends Error{constructor(message:string,public status=400){super(message);}}
const fail=(message:string,status=400):never=>{throw new LearnerError(message,status);};
export function nextMatricule(prefix:string,taken:Set<string>){
 if(!/^[A-Z0-9]{4}$/.test(prefix))fail('Le code de promotion doit avoir 4 lettres ou chiffres.');
 for(let n=1;n<=99;n++){const candidate=prefix+String(n).padStart(2,'0');if(!taken.has(candidate))return candidate;}
 const alphabet='0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ';
 for(const a of alphabet)for(const b of alphabet){if(/^\d\d$/.test(a+b))continue;const candidate=prefix+a+b;if(!taken.has(candidate))return candidate;}
 return fail('Matricules disponibles épuisés.',409);
}
function identity(b:Record<string,unknown>){
 const nom=str(b.nom).toUpperCase(),postnom=str(b.postnom).toUpperCase(),prenom=str(b.prenom),gender=str(b.gender,1),birth=str(b.birth_date,10),place=str(b.birth_place),phone=str(b.guardian_phone,10),phone2=str(b.guardian_phone2,10);
 const min=new Date(today()+'T00:00:00Z');min.setUTCFullYear(min.getUTCFullYear()-100);
 if(![nom,postnom,prenom].every(nameOk)||!['F','M'].includes(gender)||!validDate(birth)||birth>today()||birth<=min.toISOString().slice(0,10)||!place||!/^\d{10}$/.test(phone)||(phone2&&(!/^\d{10}$/.test(phone2)||phone2===phone)))fail('Vérifiez les noms, le sexe, la naissance et les contacts (10 chiffres distincts).');
 return [nom,postnom,prenom,gender,birth,place,str(b.address,240),str(b.guardian_name),phone,phone2||null];
}
export async function learnerAction(action:string,b:Record<string,unknown>,a:Account):Promise<{status:number;error?:string}>{
 if(!['admin','secretary'].includes(a.role))return {status:403,error:'Accès refusé.'};
 try{await tx(async c=>{
  const i=a.institution_id;
  await c.query('SELECT id FROM institutions WHERE id=$1 FOR UPDATE',[i]);
  const audit=async(subject:string)=>{await c.query('INSERT INTO audit_events(institution_id,actor_id,action,subject_id) VALUES($1,$2,$3,$4)',[i,a.id,action,subject]);};
  if(action==='learner-update'){
   if(!uuid(b.id)||!/^\d{1,9}$/.test(str(b.version,9)))fail('Dossier invalide.');
   const v=identity(b);
   const {rows:[same]}=await c.query('SELECT id FROM learners WHERE institution_id=$1 AND id<>$2 AND upper(nom)=upper($3) AND upper(postnom)=upper($4) AND upper(prenom)=upper($5)',[i,b.id,...v.slice(0,3)]);
   if(same)fail('Une autre personne porte déjà ces noms. Vérifiez les dossiers.',409);
   const r=await c.query('UPDATE learners SET nom=$1,postnom=$2,prenom=$3,gender=$4,birth_date=$5,birth_place=$6,address=$7,guardian_name=$8,guardian_phone=$9,guardian_phone2=$10,version=version+1 WHERE institution_id=$11 AND id=$12 AND version=$13',[...v,i,b.id,Number(b.version)]);
   if(!r.rowCount){const exists=await c.query('SELECT id FROM learners WHERE institution_id=$1 AND id=$2',[i,b.id]);fail(exists.rowCount?'Dossier modifié ailleurs : rechargez.':'Dossier introuvable.',exists.rowCount?409:404);}
   await audit(String(b.id));return;
  }
  const enrolled=str(b.enrolled_on,10);
  if(!uuid(b.promotion_id)||!validDate(enrolled)||enrolled>today())fail('Promotion et date d’inscription valides requises.');
  const {rows:[p]}=await c.query('SELECT p.id,p.code,p.year_id,p.capacity,y.start_date::text AS start_date FROM promotions p JOIN academic_years y ON y.institution_id=p.institution_id AND y.id=p.year_id WHERE p.institution_id=$1 AND p.id=$2 AND p.active AND NOT y.closed AND y.is_current',[i,b.promotion_id]);
  if(!p)fail('Promotion active de l’année courante introuvable.',404);
  if((await c.query('SELECT promotion_id FROM epst_sessions WHERE institution_id=$1 AND promotion_id=$2',[i,p.id])).rowCount)fail('Classe verrouillée par la délibération EPST.',409);
  if((await c.query('SELECT promotion_id FROM lmd_sessions WHERE institution_id=$1 AND promotion_id=$2',[i,p.id])).rowCount)fail('Promotion verrouillée par une publication LMD.',409);
  if(await periodLocked(c,i,p.id))fail('Promotion verrouillée par une délibération clôturée.',409);
  if(p.capacity!==null){const {rows:[n]}=await c.query("SELECT count(*)::int AS total FROM enrollments WHERE institution_id=$1 AND promotion_id=$2 AND status='Actif'",[i,p.id]);if(n.total>=p.capacity)fail('Capacité de la promotion atteinte.',409);}
  let learnerId:string;
  if(action==='learner'){
   const v=identity(b);
   const {rowCount}=await c.query('SELECT id FROM learners WHERE institution_id=$1 AND upper(nom)=upper($2) AND upper(postnom)=upper($3) AND upper(prenom)=upper($4)',[i,...v.slice(0,3)]);
   if(rowCount&&b.confirm_duplicate!=='yes')fail('Homonyme détecté. Vérifiez le dossier existant. Confirmez uniquement s’il s’agit d’une autre personne.',409);
   const {rows}=await c.query('SELECT matricule FROM learners WHERE institution_id=$1 AND left(matricule,4)=$2',[i,p.code]);
   const matricule=nextMatricule(p.code,new Set(rows.map(x=>x.matricule)));
   const {rows:[l]}=await c.query('INSERT INTO learners(institution_id,matricule,nom,postnom,prenom,gender,birth_date,birth_place,address,guardian_name,guardian_phone,guardian_phone2) VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12) RETURNING id',[i,matricule,...v]);learnerId=l.id;
  }else{
   if(!uuid(b.id))fail('Dossier invalide.');
   if(!(await c.query('SELECT id FROM learners WHERE institution_id=$1 AND id=$2',[i,b.id])).rowCount)fail('Dossier introuvable.',404);
   if(!(await c.query('SELECT e.id FROM enrollments e JOIN academic_years y ON y.institution_id=e.institution_id AND y.id=e.year_id WHERE e.institution_id=$1 AND e.learner_id=$2 AND y.start_date<$3::date',[i,b.id,p.start_date])).rowCount)fail('Une inscription antérieure est nécessaire.',409);
   learnerId=String(b.id);
  }
  await c.query('INSERT INTO enrollments(institution_id,learner_id,year_id,promotion_id,enrolled_on,is_reenrollment) VALUES($1,$2,$3,$4,$5,$6)',[i,learnerId,p.year_id,p.id,enrolled,action==='learner-reenroll']);
  await audit(learnerId);
 });return {status:200};}catch(e){if(e instanceof LearnerError)return {status:e.status,error:e.message};if((e as {code?:string}).code==='23505')return {status:409,error:'Inscription ou matricule déjà existant.'};throw e;}
}
