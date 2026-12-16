// V3 tests run exclusively on CI's disposable PostgreSQL, after existing regression tests.
import assert from 'node:assert/strict';
import {createHmac} from 'node:crypto';
import pg from 'pg';
import {chromium} from 'playwright';
if(process.env.SCOLIA_TEST_DATABASE!=='disposable'||process.env.SCOLIA_PLATFORM_V3!=='1')throw Error('Isolated V3 test only');
const db=new pg.Client({connectionString:process.env.DATABASE_URL});await db.connect();
const origin=process.env.TEST_ORIGIN||'http://localhost:3000';
const pass='Synthetic-Owner-Password-2026!',newPass='Synthetic-Owner-Rotated-2026!';
const email='platform-owner@example.test',authorization=process.env.SCOLIA_PLATFORM_BOOTSTRAP_TOKEN;
const fields={name:'Propriétaire fictif',email,password:pass,confirm_password:pass,authorization};
const school={slug:'v3-self-setup-fixture',institution_name:'Ecole V3 fictive',kind:'ITM',name:'Admin fictif',email:'v3-school@example.test',password:pass,confirm_password:pass};
async function post(action,body,cookie='',requestOrigin=origin){const r=await fetch(origin+'/api/'+action,{method:'POST',headers:{origin:requestOrigin,'content-type':'application/json',...(cookie?{cookie}:{})},body:JSON.stringify(body)});return {status:r.status,body:await r.json(),cookie:r.headers.get('set-cookie')?.split(';')[0]||''};}
function otp(secret,step=Math.floor(Date.now()/30000)){const alphabet='ABCDEFGHIJKLMNOPQRSTUVWXYZ234567';let value=0,bits=0;const bytes=[];for(const c of secret){value=(value<<5)|alphabet.indexOf(c);bits+=5;if(bits>=8){bytes.push((value>>>(bits-8))&255);bits-=8;}}const counter=Buffer.alloc(8);counter.writeBigUInt64BE(BigInt(step));const mac=createHmac('sha1',Buffer.from(bytes)).update(counter).digest();return String((mac.readUInt32BE(mac.at(-1)&15)&0x7fffffff)%1000000).padStart(6,'0');}
let browser;
try{
 assert.equal((await post('institution-setup',school)).status,423);
 assert.equal((await post('platform-enroll',{...fields,authorization:'invalid'})).status,403);
 assert.equal((await post('platform-confirm',{otp:'000000'})).status,403);
 assert.equal((await post('platform-enroll',fields,'','https://invalid.example')).status,403);
 browser=await chromium.launch({headless:true});const page=await browser.newPage({viewport:{width:360,height:740},isMobile:true,hasTouch:true});
 await page.goto(origin);await page.getByRole('link',{name:'Créer l’environnement'}).waitFor();
 await page.getByRole('link',{name:'Créer l’environnement'}).click();
 await page.getByRole('heading',{name:'Créer l’environnement'}).waitFor();
 // Exercise the actual client form, not just the API. Invalid authorization must be visible and unlock the button.
 await page.getByLabel('Autorisation privée du propriétaire').fill('invalid-fixture-authorization-000000000000');
 await page.getByLabel('Nom complet').fill(fields.name);
 await page.getByLabel('Adresse e-mail').fill(email);
 await page.getByLabel('Mot de passe',{exact:true}).fill(pass);
 await page.getByLabel('Confirmer le mot de passe').fill(pass);
 await page.getByRole('button',{name:'Générer mon Authenticator'}).click();
 await page.getByRole('alert').filter({hasText:'Autorisation propriétaire invalide'}).waitFor();
 assert.equal(await page.getByRole('button',{name:'Générer mon Authenticator'}).isEnabled(),true);
 await page.getByLabel('Autorisation privée du propriétaire').fill(authorization);
 await page.getByRole('button',{name:'Générer mon Authenticator'}).click();
 await page.getByRole('img',{name:'QR privé de configuration Authenticator'}).waitFor();
 await page.getByRole('button',{name:'Activer l’environnement'}).waitFor();
 const begin=await post('platform-enroll',fields);assert.equal(begin.status,200);assert.ok(begin.cookie);assert.match(begin.body.uri,/^otpauth:\/\/totp\//);assert.match(begin.body.secret,/^[A-Z2-7]{32}$/);assert.match(begin.body.qr,/^data:image\/png;base64,/);
 let step=Math.floor(Date.now()/30000);const code=otp(begin.body.secret,step);
 const concurrent=await Promise.all([post('platform-confirm',{otp:code},begin.cookie),post('platform-confirm',{otp:code},begin.cookie)]);
 assert.equal(concurrent.filter(v=>v.status===200).length,1);
 const recovery=concurrent.find(v=>v.status===200).body.recovery;assert.match(recovery,/^[A-Za-z0-9_-]{43}$/);
 assert.equal((await post('platform-enroll',fields)).status,409);
 await page.goto(origin);await page.getByRole('link',{name:'Connexion super-administrateur'}).waitFor();assert.equal(await page.getByRole('link',{name:'Créer l’environnement'}).count(),0);
 assert.equal((await post('platform-login',{email,password:pass,otp:code})).status,401);
 // Test fixture advances the stored replay counter only; no production database is reachable.
 await db.query('UPDATE platform_owner SET last_step=-1');
 const login=await post('platform-login',{email,password:pass,otp:otp(begin.body.secret)});assert.equal(login.status,200);assert.ok(login.cookie);
 assert.equal((await post('platform-login',{email,password:pass,otp:otp(begin.body.secret)})).status,401);
 assert.equal((await post('platform-reset',{email,password:newPass,confirm_password:newPass,recovery:'wrong',otp:otp(begin.body.secret)})).status,401);
 assert.equal((await post('institution-setup',school)).status,200);
 assert.equal((await post('institution-setup',school)).status,409);
 const s=await post('login',{slug:school.slug,email:school.email,password:pass});assert.equal(s.status,200);
 const {rows:[i]}=await db.query('SELECT id FROM institutions WHERE slug=$1',[school.slug]);
 assert.equal((await post('platform-school-status',{id:i.id,state:'readonly'},s.cookie)).status,401);
 assert.equal((await post('platform-school-status',{id:i.id,state:'readonly'},login.cookie)).status,200);
 assert.equal((await post('year-create',{label:'2026-2027',start_month:'9',month_count:'10',due_day:'6'},s.cookie)).status,423);
 assert.equal((await fetch(origin+'/',{headers:{cookie:s.cookie}})).status,200);
 await assert.rejects(db.query("INSERT INTO learners(institution_id,matricule,nom,postnom,prenom) VALUES($1,'FICTIF','Test','Test','Test')",[i.id]),e=>e.code==='42501');
 assert.equal((await post('platform-school-status',{id:i.id,state:'suspended'},login.cookie)).status,200);
 assert.equal((await post('login',{slug:school.slug,email:school.email,password:pass})).status,401);
 assert.equal((await post('year-create',{label:'2026-2027',start_month:'9',month_count:'10',due_day:'6'},s.cookie)).status,401);
 assert.equal((await post('platform-school-status',{id:i.id,state:'active'},login.cookie)).status,200);
 const again=await post('login',{slug:school.slug,email:school.email,password:pass});assert.equal(again.status,200);
 assert.equal((await post('year-create',{label:'2026-2027',start_month:'9',month_count:'10',due_day:'6'},again.cookie)).status,200);
 await db.query('UPDATE platform_owner SET last_step=-1');
 const reset=await post('platform-reset',{email,password:newPass,confirm_password:newPass,recovery,otp:otp(begin.body.secret)});assert.equal(reset.status,200);assert.notEqual(reset.body.recovery,recovery);
 assert.equal((await post('platform-school-status',{id:i.id,state:'readonly'},login.cookie)).status,401);
 await db.query('UPDATE platform_owner SET last_step=-1');
 assert.equal((await post('platform-reset',{email,password:pass,confirm_password:pass,recovery,otp:otp(begin.body.secret)})).status,401);
 assert.equal((await post('platform-login',{email,password:pass,otp:otp(begin.body.secret)})).status,401);
 assert.equal((await post('platform-login',{email,password:newPass,otp:otp(begin.body.secret)})).status,200);
 console.log('V3 checks passed: bootstrap authorization, one-time initialization, TOTP replay, school signup, tenant state, password recovery and session revocation.');
}finally{await browser?.close();await db.end();}
