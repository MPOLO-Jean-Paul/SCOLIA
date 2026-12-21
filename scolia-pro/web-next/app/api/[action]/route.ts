import {NextRequest,NextResponse} from 'next/server';
import {cookies} from 'next/headers';
import {db,tx} from '../../../lib/db';
import {cookieName,currentAccount,digest,hashPassword,setSession,sessionSeconds,token,verifyPassword} from '../../../lib/auth';
import {catalogAction,catalogActions} from '../../../lib/catalog';
import {learnerAction,learnerActions} from '../../../lib/learners';
import {assignCode} from '../../../lib/anonymous';
import {cashAction,cashActions} from '../../../lib/cash';
import {collectPayment,cancelPayment} from '../../../lib/finance';
import {sponsorshipAction,sponsorshipActions} from '../../../lib/sponsorships';
import {teachingAction,teachingActions} from '../../../lib/teaching';
import {markAction,markActions} from '../../../lib/marks';
import {deliberationAction,deliberationActions} from '../../../lib/deliberations';
import {epstAction,epstActions} from '../../../lib/epst';
import {lmdAction,lmdActions} from '../../../lib/lmd';
import {debtAction,debtActions} from '../../../lib/lmd-debts';
import {attendanceAction,attendanceActions} from '../../../lib/attendance';
import {staffAttendanceAction,staffAttendanceActions} from '../../../lib/staff-attendance';
import {payrollAction,payrollActions} from '../../../lib/payroll';
import {recordPayrollPayment} from '../../../lib/payroll-payment';
import {examAction,examActions} from '../../../lib/exams';
import {platformAction} from '../../../lib/platform';
import {platformEnabled,platformReady} from '../../../lib/platform-state';
import {nativeRegistry,registryContentType} from '../../../lib/native-registry';
import {nativePointage} from '../../../lib/native-pointage';
import {nativeActions} from '../../../lib/native-api-policy';
export const runtime='nodejs';
const roles=['secretary','accountant','teacher','promoter','admin','staff'];
const error=(message:string,status=400)=>NextResponse.json({error:message},{status,headers:{'Cache-Control':'no-store'}});
const ok=(data:object={})=>NextResponse.json(data,{headers:{'Cache-Control':'no-store'}});
const clean=(x:unknown,max=120)=>typeof x==='string'&&x.length<=max?x.trim():'';
const emailOf=(x:unknown)=>clean(x,254).toLowerCase();
const validEmail=(x:string)=>/^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(x);
const passwordOf=(x:unknown)=>typeof x==='string'&&x.length<=128?x:'';
export async function POST(req:NextRequest,{params}:{params:Promise<{action:string}>}){
 const {action}=await params;
 if(!nativeActions.has(action))return error('Route indisponible.',404);
 if(req.headers.get('origin')!==req.nextUrl.origin || req.headers.get('content-type')?.split(';',1)[0].trim().toLowerCase()!=='application/json')return error('Origine ou type de contenu non autorisé.',403);
 const limit=8192,declared=req.headers.get('content-length');
 if(declared!==null&&(!/^\d+$/.test(declared)||Number(declared)>limit))return error('Requête trop volumineuse.',413);
 if(!req.body)return error('Requête invalide.');
 const reader=req.body.getReader(),decoder=new TextDecoder('utf-8',{fatal:true});
 let raw='',size=0;
 try{
  while(true){
   const {done,value}=await reader.read();if(done)break;
   size+=value.byteLength;
   if(size>limit){await reader.cancel().catch(()=>{});return error('Requête trop volumineuse.',413);}
   raw+=decoder.decode(value,{stream:true});
  }
  raw+=decoder.decode();
 }catch{await reader.cancel().catch(()=>{});return error('Requête invalide.');}finally{reader.releaseLock();}
 let b:Record<string,unknown>;try{b=JSON.parse(raw);if(!b||Array.isArray(b)||typeof b!=='object')return error('Requête invalide.');}catch{return error('Requête invalide.');}
 try{
  if(action.startsWith('platform-')){const result=await platformAction(action,b);return NextResponse.json(result.data,{status:result.status,headers:{'Cache-Control':'no-store'}});}
  if(action!=='logout'&&!await platformReady())return error('La plateforme doit être initialisée par JP Services.',423);
  if(action==='login'){
   const slug=clean(b.slug,60).toLowerCase(),email=emailOf(b.email),password=passwordOf(b.password);
   if(!slug||!validEmail(email)||!password)return error('Identifiants invalides.',401);
   const key=digest(slug+'|'+email);
   const lim=await db().query("INSERT INTO login_limits(key,window_start,attempts) VALUES($1,now(),1) ON CONFLICT(key) DO UPDATE SET attempts=CASE WHEN login_limits.window_start<now()-interval '15 minutes' THEN 1 ELSE login_limits.attempts+1 END,window_start=CASE WHEN login_limits.window_start<now()-interval '15 minutes' THEN now() ELSE login_limits.window_start END RETURNING attempts",[key]);
   if(lim.rows[0].attempts>10)return error('Réessayez dans 15 minutes.',429);
   const {rows:[a]}=await db().query('SELECT a.* FROM accounts a JOIN institutions i ON i.id=a.institution_id WHERE i.slug=$1 AND a.email=$2 AND a.active'+(platformEnabled()?" AND i.access_state<>'suspended'":''),[slug,email]);
   const valid=await verifyPassword(password,a?.password_hash??('00000000000000000000000000000000:'+ '00'.repeat(64)));
   if(!a||!valid)return error('Identifiants invalides.',401);
   const t=token(),remember=b.remember==='yes';
   const issued=await tx(async c=>{
    // Recheck account and institution after password verification, before issuing a session.
    const {rows:[fresh]}=await c.query(`
      SELECT a.password_hash FROM accounts a JOIN institutions i ON i.id=a.institution_id
      WHERE a.id=$1 AND a.institution_id=$2 AND a.active AND a.email=$3 AND i.slug=$4
        AND i.access_state<>'suspended'
      FOR SHARE OF i FOR UPDATE OF a`,[a.id,a.institution_id,email,slug]);
    if(!fresh||fresh.password_hash!==a.password_hash)return false;
    await c.query("INSERT INTO sessions(token_hash,institution_id,account_id,expires_at) VALUES($1,$2,$3,now()+$4::int*interval '1 second')",[digest(t),a.institution_id,a.id,sessionSeconds(remember)]);
    await c.query('DELETE FROM login_limits WHERE key=$1',[key]);return true;
   });
   if(!issued)return error('Identifiants invalides.',401);
   await setSession(t,remember);return ok();
  }
  if(action==='institution-setup'){
   if(await currentAccount())return error('Déconnectez-vous avant de configurer un nouvel établissement.',409);
   const code=clean(b.setup_code,43),slug=clean(b.slug,60).toLowerCase(),name=clean(b.institution_name),kind=clean(b.kind,12),admin=clean(b.name),email=emailOf(b.email),password=passwordOf(b.password);
   const self=platformEnabled();
   if(!self&&!/^[A-Za-z0-9_-]{43}$/.test(code))return error('Code de configuration invalide.');
   if(self){const {rows:[r]}=await db().query("INSERT INTO login_limits(key,window_start,attempts) VALUES($1,now(),1) ON CONFLICT(key) DO UPDATE SET attempts=CASE WHEN login_limits.window_start<now()-interval '15 minutes' THEN 1 ELSE login_limits.attempts+1 END,window_start=CASE WHEN login_limits.window_start<now()-interval '15 minutes' THEN now() ELSE login_limits.window_start END RETURNING attempts",[digest('school-signup-global')]);if(r.attempts>20)return error('Réessayez dans 15 minutes.',429);}
   if(!/^[a-z0-9-]{3,60}$/.test(slug)||!name||!['ITM','IEM','EPST','ESU'].includes(kind)||!admin||!validEmail(email))return error('Vérifiez les informations de l’établissement et de son administrateur.');
   if(password.length<12||password!==passwordOf(b.confirm_password))return error('Choisissez un mot de passe de 12 caractères minimum et confirmez-le.');
   const codeHash=digest(code);
   if(!self&&!(await db().query('SELECT 1 FROM institution_setup_codes WHERE token_hash=$1 AND used_at IS NULL AND expires_at>now()',[codeHash])).rowCount)return error('Code de configuration expiré, utilisé ou invalide.',403);
   const h=await hashPassword(password);
   const result=await tx(async c=>{
    if(!self){const grant=await c.query('SELECT 1 FROM institution_setup_codes WHERE token_hash=$1 AND used_at IS NULL AND expires_at>now() FOR UPDATE',[codeHash]);if(!grant.rowCount)return 'invalid';}
    const {rows:[i]}=await c.query('INSERT INTO institutions(slug,name,kind) VALUES($1,$2,$3) ON CONFLICT(slug) DO NOTHING RETURNING id',[slug,name,kind]);
    if(!i)return 'duplicate';
    const {rows:[a]}=await c.query("INSERT INTO accounts(institution_id,email,name,role,password_hash) VALUES($1,$2,$3,'admin',$4) RETURNING id",[i.id,email,admin,h]);
    if(!self)await c.query('UPDATE institution_setup_codes SET used_at=now(),institution_id=$2 WHERE token_hash=$1',[codeHash,i.id]);
    await c.query("INSERT INTO audit_events(institution_id,actor_id,action,subject_id) VALUES($1,$2,'institution.setup',$3)",[i.id,a.id,i.id]);
    return 'created';
   });
   return result==='created'?ok():result==='duplicate'?error('Cet identifiant est déjà utilisé. Choisissez-en un autre.',409):error('Code de configuration expiré, utilisé ou invalide.',403);
  }
  if(action==='activate'){
   const code=clean(b.code,128),name=clean(b.name),password=passwordOf(b.password);
   if(!/^[A-Za-z0-9_-]{43}$/.test(code))return error('Code d’invitation incomplet ou invalide : 43 caractères sont attendus.');
   if(!name)return error('Renseignez votre nom complet.');
   if(password.length<12)return error('Le mot de passe doit contenir entre 12 et 128 caractères.');
   const h=await hashPassword(password);
   const activated=await tx(async c=>{const {rows:[i]}=await c.query('SELECT * FROM invitations WHERE token_hash=$1 AND used_at IS NULL AND expires_at>now() FOR UPDATE',[digest(code)]);if(!i)return false;
    const {rows:[a]}=await c.query('INSERT INTO accounts(institution_id,email,name,role,password_hash) VALUES($1,$2,$3,$4,$5) ON CONFLICT(institution_id,email) DO NOTHING RETURNING id',[i.institution_id,i.email,name,i.role,h]);if(!a)return false;
    await c.query('UPDATE invitations SET used_at=now() WHERE token_hash=$1',[digest(code)]);
    await c.query("INSERT INTO audit_events(institution_id,actor_id,action,subject_id) VALUES($1,$2,'account.activate',$3)",[i.institution_id,a.id,a.id]);return true;});
   return activated?ok():error('Invitation expirée, utilisée ou invalide.',400);
  }
  if(action==='logout'){const jar=await cookies(),t=jar.get(cookieName)?.value;if(t)await db().query('DELETE FROM sessions WHERE token_hash=$1',[digest(t)]);jar.set(cookieName,'',{path:'/',httpOnly:true,secure:process.env.NODE_ENV==='production',sameSite:'lax',maxAge:0});return ok();}
  const a=await currentAccount();if(!a)return error('Connexion requise.',401);
  if(action==='pointage-context')return ok(await nativePointage(a));
  if(action==='learner-registry'||action==='registry-export'){
   const result=await nativeRegistry(action,b,a);
   if(result.error)return error(result.error,result.status);
   if(result.bytes)return new Response(result.bytes,{headers:{
    'Content-Type':registryContentType,'Cache-Control':'no-store',
    'Content-Disposition':'attachment; filename="registre-apprenants-scolia.xlsx"',
   }});
   return ok(result.data??{});
  }
  if(a.access_state==='readonly'&&action!=='learner-search')return error('Votre établissement est en lecture seule.',423);
  if(action==='password-change'){
   const previous=passwordOf(b.current_password),next=passwordOf(b.new_password),confirmation=passwordOf(b.confirm_password);
   if(!previous||next.length<12||next!==confirmation||previous===next)return error('Saisissez un nouveau mot de passe différent, de 12 caractères minimum, et confirmez-le.');
   const key=digest('password-change|'+a.institution_id+'|'+a.id);
   const limit=await db().query("INSERT INTO login_limits(key,window_start,attempts) VALUES($1,now(),1) ON CONFLICT(key) DO UPDATE SET attempts=CASE WHEN login_limits.window_start<now()-interval '15 minutes' THEN 1 ELSE login_limits.attempts+1 END,window_start=CASE WHEN login_limits.window_start<now()-interval '15 minutes' THEN now() ELSE login_limits.window_start END RETURNING attempts",[key]);
   if(limit.rows[0].attempts>5)return error('Réessayez dans 15 minutes.',429);
   const {rows:[account]}=await db().query('SELECT password_hash FROM accounts WHERE id=$1 AND institution_id=$2 AND active',[a.id,a.institution_id]);
   if(!account||!await verifyPassword(previous,account.password_hash))return error('Mot de passe actuel incorrect.',403);
   const jar=await cookies(),session=jar.get(cookieName)?.value;
   if(!session)return error('Connexion requise.',401);
   const replacement=await hashPassword(next);
   const changed=await tx(async c=>{
    const {rows:[fresh]}=await c.query('SELECT password_hash FROM accounts WHERE id=$1 AND institution_id=$2 AND active FOR UPDATE',[a.id,a.institution_id]);
    if(!fresh||fresh.password_hash!==account.password_hash)return false;
    const activeSession=await c.query('SELECT 1 FROM sessions WHERE token_hash=$1 AND institution_id=$2 AND account_id=$3 AND expires_at>now() FOR UPDATE',[digest(session),a.institution_id,a.id]);
    if(!activeSession.rowCount)return false;
    await c.query('UPDATE accounts SET password_hash=$1 WHERE institution_id=$2 AND id=$3',[replacement,a.institution_id,a.id]);
    await c.query('DELETE FROM sessions WHERE institution_id=$1 AND account_id=$2',[a.institution_id,a.id]);
    await c.query('DELETE FROM login_limits WHERE key=$1',[key]);
    await c.query("INSERT INTO audit_events(institution_id,actor_id,action,subject_id) VALUES($1,$2,'account.password-change',$3)",[a.institution_id,a.id,a.id]);return true;
   });
   if(!changed)return error('Session ou mot de passe modifié. Reconnectez-vous.',409);
   jar.set(cookieName,'',{path:'/',httpOnly:true,secure:process.env.NODE_ENV==='production',sameSite:'lax',maxAge:0});
   return ok();
  }
  if(catalogActions.includes(action)){const r=await catalogAction(action,b,a);return r.error?error(r.error,r.status):ok();}
  if(action==='invite'){
   if(a.role!=='admin')return error('Accès refusé.',403);
   const email=emailOf(b.email),role=clean(b.role,20);if(!validEmail(email)||!roles.includes(role))return error('Adresse ou rôle invalide.');
   const t=token();
   await tx(async c=>{await c.query("INSERT INTO invitations(token_hash,institution_id,email,role,expires_at,created_by) VALUES($1,$2,$3,$4,now()+interval '24 hours',$5)",[digest(t),a.institution_id,email,role,a.id]);await c.query("INSERT INTO audit_events(institution_id,actor_id,action,subject_id) VALUES($1,$2,'account.invite',$3)",[a.institution_id,a.id,email]);});return ok({code:t});
  }
  if(action==='account-status'){
   if(a.role!=='admin')return error('Accès refusé.',403);
   const id=clean(b.id,36),status=clean(b.status,12);
   if(!/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(id)||!['active','suspended'].includes(status))return error('Compte ou statut invalide.');
   const active=status==='active';
   const changed=await tx(async c=>{
    const {rows:[actor]}=await c.query("SELECT id FROM accounts WHERE id=$1 AND institution_id=$2 AND role='admin' AND active FOR UPDATE",[a.id,a.institution_id]);
    if(!actor)return false;
    const {rows:[target]}=await c.query("SELECT id,active FROM accounts WHERE id=$1 AND institution_id=$2 AND role<>'admin' FOR UPDATE",[id,a.institution_id]);
    if(!target)return false;
    if(target.active!==active){
     await c.query('UPDATE accounts SET active=$1 WHERE id=$2 AND institution_id=$3',[active,id,a.institution_id]);
     if(!active)await c.query('DELETE FROM sessions WHERE account_id=$1 AND institution_id=$2',[id,a.institution_id]);
     await c.query('INSERT INTO audit_events(institution_id,actor_id,action,subject_id) VALUES($1,$2,$3,$4)',[a.institution_id,a.id,active?'account.reactivate':'account.suspend',id]);
    }
    return true;
   });
   return changed?ok():error('Compte introuvable ou protégé.',404);
  }
  if(deliberationActions.includes(action)){const r=await deliberationAction(action,b,a);return r.error?error(r.error,r.status):ok();}
  if(markActions.includes(action)){const r=await markAction(action,b,a);return r.error?error(r.error,r.status):ok();}
  if(action==='payroll-payment'){const r=await recordPayrollPayment(b,a);return r.error?error(r.error,r.status):ok();}
  if(examActions.includes(action)){const r=await examAction(action,b,a);return r.error?error(r.error,r.status):ok();}
  if(payrollActions.includes(action)){const r=await payrollAction(action,b,a);return r.error?error(r.error,r.status):ok();}
  if(staffAttendanceActions.includes(action)){const r=await staffAttendanceAction(action,b,a);return r.error?error(r.error,r.status):ok();}
  if(attendanceActions.includes(action)){const r=await attendanceAction(action,b,a);return r.error?error(r.error,r.status):ok();}
  if(debtActions.includes(action)){const r=await debtAction(action,b,a);return r.error?error(r.error,r.status):ok();}
  if(lmdActions.includes(action)){const r=await lmdAction(action,b,a);return r.error?error(r.error,r.status):ok();}
  if(epstActions.includes(action)){const r=await epstAction(action,b,a);return r.error?error(r.error,r.status):ok();}
  if(teachingActions.includes(action)){const r=await teachingAction(action,b,a);return r.error?error(r.error,r.status):ok();}
  if(sponsorshipActions.includes(action)){const r=await sponsorshipAction(action,b,a);return r.error?error(r.error,r.status):ok();}
  if(cashActions.includes(action)){const r=await cashAction(action,b,a);return r.error?error(r.error,r.status):ok();}
  if(action==='payment-cancel'){const r=await cancelPayment(b,a);return r.error?error(r.error,r.status):ok();}
  if(action==='payment-collect'){const r=await collectPayment(b,a);return r.error?error(r.error,r.status):ok({receipt:r.receipt});}
  if(action==='anonymous-assign'){const r=await assignCode(b,a);return r.error?error(r.error,r.status):ok();}
  if(action==='learner-search'){
   if(!['admin','secretary'].includes(a.role))return error('Accès refusé.',403);
   const q=clean(b.q,100);if(q.length<2)return error('Saisissez au moins deux caractères.');
   const terms=q.split(/\s+/).filter(Boolean).slice(0,8);
   const {rows}=await db().query("SELECT l.id,l.nom,l.postnom,l.prenom,e.anonymous_code,p.code AS promotion FROM learners l LEFT JOIN academic_years y ON y.institution_id=l.institution_id AND y.is_current LEFT JOIN enrollments e ON e.institution_id=l.institution_id AND e.learner_id=l.id AND e.year_id=y.id LEFT JOIN promotions p ON p.institution_id=e.institution_id AND p.id=e.promotion_id WHERE l.institution_id=$1 AND NOT EXISTS (SELECT 1 FROM unnest($2::text[]) AS t(term) WHERE strpos(upper(concat_ws(' ',l.nom,l.postnom,l.prenom,l.matricule,l.guardian_phone,l.guardian_phone2,e.anonymous_code)),upper(t.term))=0) ORDER BY l.nom,l.postnom,l.prenom,l.id LIMIT 51",[a.institution_id,terms]);
   return ok({items:rows.slice(0,50),more:rows.length>50});
  }
  if(learnerActions.includes(action)){const r=await learnerAction(action,b,a);return r.error?error(r.error,r.status):ok();}
  return error('Action inconnue.',404);
 }catch(e){if(typeof e==='object'&&e!==null&&'code' in e&&e.code==='42501')return error('Accès en écriture interdit.',423);console.error('SCOLIA request failed',action,e instanceof Error?e.name:'unknown');return error('Service temporairement indisponible.',503);}
}
