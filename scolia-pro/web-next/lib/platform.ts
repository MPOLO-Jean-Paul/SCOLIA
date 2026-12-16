import 'server-only';
import {createCipheriv,createDecipheriv,createHmac,randomBytes,timingSafeEqual} from 'node:crypto';
import {cookies} from 'next/headers';
import QRCode from 'qrcode';
import {db,tx} from './db';
import {digest,hashPassword,verifyPassword,token} from './auth';
import {platformEnabled,platformReady} from './platform-state';
const secure=process.env.NODE_ENV==='production';
const sessionCookie=secure?'__Host-scolia_owner':'scolia_owner';
const pendingCookie=secure?'__Host-scolia_enrollment':'scolia_enrollment';
const opts={httpOnly:true,secure,sameSite:'strict' as const,path:'/'};
const clean=(v:unknown,max=128)=>typeof v==='string'&&v.length<=max?v.trim():'';
const password=(v:unknown)=>typeof v==='string'&&v.length<=128?v:'';
const fail=(error:string,status=400)=>({status,data:{error}});
const ok=(data:Record<string,unknown>={})=>({status:200,data});
const equal=(a:string,b:string)=>timingSafeEqual(Buffer.from(digest(a),'hex'),Buffer.from(digest(b),'hex'));
function key(){const k=process.env.SCOLIA_PLATFORM_MFA_KEY??'';if(!/^[0-9a-f]{64}$/i.test(k))throw Error('MFA key not configured');return Buffer.from(k,'hex');}
function encrypt(seed:Buffer){const iv=randomBytes(12),cipher=createCipheriv('aes-256-gcm',key(),iv);return [iv,Buffer.concat([cipher.update(seed),cipher.final()]),cipher.getAuthTag()].map(v=>v.toString('base64url')).join('.');}
function decrypt(value:string){const [iv,ct,tag]=value.split('.').map(v=>Buffer.from(v,'base64url'));const d=createDecipheriv('aes-256-gcm',key(),iv);d.setAuthTag(tag);return Buffer.concat([d.update(ct),d.final()]);}
function base32(seed:Buffer){const alphabet='ABCDEFGHIJKLMNOPQRSTUVWXYZ234567';let n=0,bits=0,out='';for(const v of seed){n=(n<<8)|v;bits+=8;while(bits>=5){out+=alphabet[(n>>>(bits-5))&31];bits-=5;}}if(bits)out+=alphabet[(n<<(5-bits))&31];return out;}
function verifyTotp(seed:Buffer,value:unknown,last:number){const code=clean(value,6);if(!/^\d{6}$/.test(code))return null;const now=Math.floor(Date.now()/30000);for(const step of [now,now-1,now+1]){if(step<=last)continue;const counter=Buffer.alloc(8);counter.writeBigUInt64BE(BigInt(step));const mac=createHmac('sha1',seed).update(counter).digest(),offset=mac[mac.length-1]&15;const candidate=String((mac.readUInt32BE(offset)&0x7fffffff)%1000000).padStart(6,'0');if(equal(candidate,code))return step;}return null;}
async function allowed(name:string,max:number){const {rows:[r]}=await db().query("INSERT INTO login_limits(key,window_start,attempts) VALUES($1,now(),1) ON CONFLICT(key) DO UPDATE SET attempts=CASE WHEN login_limits.window_start<now()-interval '15 minutes' THEN 1 ELSE login_limits.attempts+1 END,window_start=CASE WHEN login_limits.window_start<now()-interval '15 minutes' THEN now() ELSE login_limits.window_start END RETURNING attempts",[digest('platform|'+name)]);return r.attempts<=max;}
export async function ownerSession(){if(!platformEnabled()||!await platformReady())return null;const t=(await cookies()).get(sessionCookie)?.value;if(!t)return null;const {rows:[r]}=await db().query('SELECT o.name,o.email FROM platform_owner o CROSS JOIN platform_sessions s WHERE o.singleton AND s.token_hash=$1 AND s.expires_at>now()',[digest(t)]);return (r as {name:string;email:string}|undefined)??null;}
export async function platformAction(action:string,b:Record<string,unknown>){
 if(!platformEnabled())return fail('Fonction indisponible.',404);
 const jar=await cookies();
 if(action==='platform-enroll'){
  if(await platformReady())return fail('Environnement déjà initialisé.',409);
  if(!await allowed('bootstrap',8)){console.warn('SCOLIA owner enrollment: rate limited');return fail('Trop de tentatives. Réessayez après la fenêtre de sécurité de 15 minutes.',429);}
  const expected=process.env.SCOLIA_PLATFORM_BOOTSTRAP_TOKEN??'',provided=clean(b.authorization,256);
  if(expected.length<32){console.error('SCOLIA owner enrollment: bootstrap configuration missing');return fail('Initialisation non configurée sur le serveur.',503);}
  if(!provided||!equal(expected,provided)){console.warn('SCOLIA owner enrollment: authorization rejected');return fail('Autorisation propriétaire invalide. Copiez la valeur exacte de SCOLIA_PLATFORM_BOOTSTRAP_TOKEN depuis Vercel.',403);}
  const name=clean(b.name),email=clean(b.email,254).toLowerCase(),pass=password(b.password);
  if(!name||!/^\S+@\S+\.\S+$/.test(email)||pass.length<12||pass!==password(b.confirm_password)){console.warn('SCOLIA owner enrollment: form validation rejected');return fail('Vérifiez votre nom, votre adresse e-mail et les deux mots de passe identiques (12 à 128 caractères).');}
  if(!/^[0-9a-f]{64}$/i.test(process.env.SCOLIA_PLATFORM_MFA_KEY??'')){console.error('SCOLIA owner enrollment: MFA configuration missing');return fail('La configuration sécurisée Authenticator est indisponible sur le serveur.',503);}
  const seed=randomBytes(20),secret=base32(seed),cipher=encrypt(seed),t=token(),h=await hashPassword(pass);
  const uri='otpauth://totp/'+encodeURIComponent('SCOLIA JP Services:'+email)+'?secret='+secret+'&issuer='+encodeURIComponent('SCOLIA JP Services')+'&algorithm=SHA1&digits=6&period=30';
  const qr=await QRCode.toDataURL(uri,{width:256,margin:2});
  const started=await tx(async c=>{await c.query('SELECT singleton FROM platform_state WHERE singleton FOR UPDATE');if((await c.query('SELECT 1 FROM platform_owner')).rowCount)return false;await c.query('DELETE FROM platform_enrollment');await c.query("INSERT INTO platform_enrollment(token_hash,name,email,password_hash,totp_cipher,expires_at) VALUES($1,$2,$3,$4,$5,now()+interval '10 minutes')",[digest(t),name,email,h,cipher]);return true;});
  if(!started)return fail('Environnement déjà initialisé.',409);
  jar.set(pendingCookie,t,{...opts,maxAge:600});console.info('SCOLIA owner enrollment: QR prepared');return ok({uri,secret,qr});
 }
 if(action==='platform-confirm'){
  if(await platformReady())return fail('Environnement déjà initialisé.',409);
  if(!await allowed('confirm',10))return fail('Réessayez dans 15 minutes.',429);
  const t=jar.get(pendingCookie)?.value;if(!t)return fail('Initialisation expirée.',403);
  const recovery=token();
  const created=await tx(async c=>{
   await c.query('SELECT singleton FROM platform_state WHERE singleton FOR UPDATE');
   if((await c.query('SELECT 1 FROM platform_owner')).rowCount)return false;
   const {rows:[p]}=await c.query('SELECT * FROM platform_enrollment WHERE token_hash=$1 AND expires_at>now() FOR UPDATE',[digest(t)]);if(!p)return false;
   const step=verifyTotp(decrypt(p.totp_cipher),b.otp,-1);if(step===null)return false;
   await c.query('INSERT INTO platform_owner(name,email,password_hash,totp_cipher,last_step,recovery_hash) VALUES($1,$2,$3,$4,$5,$6)',[p.name,p.email,p.password_hash,p.totp_cipher,step,digest(recovery)]);
   await c.query('UPDATE platform_state SET initialized_at=now() WHERE singleton');
   await c.query('DELETE FROM platform_enrollment');
   await c.query("INSERT INTO platform_audit(action) VALUES('owner.initialize')");return true;
  });
  if(!created)return fail('Code invalide, expiré ou environnement déjà créé.',403);
  jar.set(pendingCookie,'',{...opts,maxAge:0});return ok({recovery});
 }
 if(!await platformReady())return fail('Initialisez d’abord la plateforme.',423);
 if(action==='platform-login'||action==='platform-reset'){
  const email=clean(b.email,254).toLowerCase(),pass=password(b.password),reset=action==='platform-reset';
  if(!await allowed('owner-'+action,10))return fail('Réessayez dans 15 minutes.',429);
  if(!email||!pass||reset&&(pass.length<12||pass!==password(b.confirm_password)))return fail('Vérifiez vos identifiants.');
  const session=token(),replacement=reset?await hashPassword(pass):null,nextRecovery=reset?token():null;
  const accepted=await tx(async c=>{
   const {rows:[o]}=await c.query('SELECT * FROM platform_owner WHERE singleton FOR UPDATE');
   if(!o||o.email!==email)return false;
   if(reset?!equal(digest(clean(b.recovery,128)),o.recovery_hash):!await verifyPassword(pass,o.password_hash))return false;
   const step=verifyTotp(decrypt(o.totp_cipher),b.otp,Number(o.last_step));if(step===null)return false;
   if(reset){await c.query('UPDATE platform_owner SET password_hash=$1,last_step=$2,recovery_hash=$3 WHERE singleton',[replacement,step,digest(nextRecovery!)]);await c.query('DELETE FROM platform_sessions');}
   else{await c.query('UPDATE platform_owner SET last_step=$1 WHERE singleton',[step]);await c.query('DELETE FROM platform_sessions WHERE expires_at<=now()');await c.query("INSERT INTO platform_sessions(token_hash,expires_at) VALUES($1,now()+interval '1 hour')",[digest(session)]);}
   await c.query('INSERT INTO platform_audit(action) VALUES($1)',[reset?'owner.reset-password':'owner.login']);return true;
  });
  if(!accepted)return fail('Identifiants ou code de vérification invalides.',401);
  if(reset){jar.set(sessionCookie,'',{...opts,maxAge:0});return ok({recovery:nextRecovery});}
  jar.set(sessionCookie,session,{...opts,maxAge:3600});return ok();
 }
 if(action==='platform-logout'){const t=jar.get(sessionCookie)?.value;if(t)await db().query('DELETE FROM platform_sessions WHERE token_hash=$1',[digest(t)]);jar.set(sessionCookie,'',{...opts,maxAge:0});return ok();}
 const owner=await ownerSession();if(!owner)return fail('Connexion super-administrateur requise.',401);
 if(action==='platform-school-status'){
  const id=clean(b.id,36),state=clean(b.state,20),t=jar.get(sessionCookie)?.value;
  if(!/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(id)||!['active','readonly','suspended'].includes(state)||!t)return fail('Établissement ou statut invalide.');
  const changed=await tx(async c=>{
   const auth=await c.query('SELECT 1 FROM platform_sessions WHERE token_hash=$1 AND expires_at>now() FOR SHARE',[digest(t)]);if(!auth.rowCount)return false;
   const {rows:[i]}=await c.query('SELECT access_state FROM institutions WHERE id=$1 FOR UPDATE',[id]);if(!i)return false;
   await c.query('UPDATE institutions SET access_state=$1 WHERE id=$2',[state,id]);
   if(state==='suspended')await c.query('DELETE FROM sessions WHERE institution_id=$1',[id]);
   await c.query("INSERT INTO platform_audit(action,institution_id,previous_state,next_state) VALUES('school.status',$1,$2,$3)",[id,i.access_state,state]);return true;
  });
  return changed?ok():fail('Établissement ou session introuvable.',404);
 }
 return fail('Action inconnue.',404);
}
