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
 await page.goto(origin);await page.getByRole('heading',{name:'Connexion',exact:true}).waitFor();assert.equal(await page.locator('a[href="/plateforme"]').count(),1);assert.equal(await page.getByRole('link',{name:'Créer l’environnement'}).count(),0);
 const ownerEntry=page.getByRole('link',{name:'SCOLIA Pro — accès super-administrateur',exact:true});assert.equal(await ownerEntry.locator('img[src="/scolia.svg"]').count(),1);
 await ownerEntry.tap();await page.getByRole('heading',{name:'Super-administration'}).waitFor();assert.match(await page.locator('meta[name="robots"]').getAttribute('content'),/noindex/);
 await page.getByLabel('Adresse e-mail').waitFor();await page.getByLabel('Mot de passe',{exact:true}).waitFor();await page.getByLabel('Code Authenticator à six chiffres').waitFor();assert.equal(await page.locator('.owner-shell').count(),0);
 await page.getByRole('link',{name:'Connexion établissement'}).click();await page.getByRole('heading',{name:'Connexion',exact:true}).waitFor();await ownerEntry.focus();await ownerEntry.press('Enter');await page.getByRole('heading',{name:'Super-administration'}).waitFor();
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
 // Verify authenticated owner layout at mobile and desktop widths, with a disposable session.
 const ownerPage=await browser.newPage({viewport:{width:360,height:740},isMobile:true,hasTouch:true});
 // Use the real login form and let Chromium accept the server's cookie, instead of injecting a __Host- cookie on HTTP.
 await db.query('UPDATE platform_owner SET last_step=-1');
 await ownerPage.goto(origin+'/plateforme');await ownerPage.getByLabel('Adresse e-mail').fill(email);await ownerPage.getByLabel('Mot de passe',{exact:true}).fill(pass);await ownerPage.getByLabel('Code Authenticator à six chiffres').fill(otp(begin.body.secret));const response=ownerPage.waitForResponse(r=>r.url().endsWith('/api/platform-login')&&r.request().method()==='POST');await ownerPage.getByRole('button',{name:'Se connecter',exact:true}).click();assert.equal((await response).status(),200);await ownerPage.getByRole('heading',{name:'Administration générale'}).waitFor();
 const noOverflow=async p=>assert.equal(await p.evaluate(()=>document.documentElement.scrollWidth>innerWidth+1),false);
 await noOverflow(ownerPage);
 // Real mobile content scroll: header and bottom navigation stay in place.
 const fixedBars=async p=>{const before=await p.evaluate(()=>{const h=document.querySelector('.owner-header'),n=document.querySelector('.owner-bottom-nav'),m=document.querySelector('.owner-main');return {header:h.getBoundingClientRect().top,title:document.querySelector('.owner-pagebar').getBoundingClientRect().top,nav:n.getBoundingClientRect().top,overflow:m.scrollHeight-m.clientHeight};});assert.ok(before.overflow>0,'scrollable content expected');await p.locator('.owner-main').evaluate(e=>e.scrollTop=e.scrollHeight);const after=await p.evaluate(()=>({header:document.querySelector('.owner-header').getBoundingClientRect().top,title:document.querySelector('.owner-pagebar').getBoundingClientRect().top,nav:document.querySelector('.owner-bottom-nav').getBoundingClientRect().top,scroll:document.querySelector('.owner-main').scrollTop,root:window.scrollY}));assert.ok(after.scroll>0);assert.equal(after.root,0);assert.ok(Math.abs(after.header-before.header)<1);assert.ok(Math.abs(after.title-before.title)<1);assert.ok(Math.abs(after.nav-before.nav)<1);await p.locator('.owner-main').evaluate(e=>e.scrollTop=0);};
 await fixedBars(ownerPage);assert.equal(await ownerPage.locator('.owner-shell').evaluate(e=>getComputedStyle(e).fontFamily.includes('SCOLIA Roboto')),true);
 await ownerPage.evaluate(()=>{document.documentElement.dataset.theme='light';localStorage.setItem('scolia.web.theme','light');});
 assert.equal(await ownerPage.locator('.owner-shell').evaluate(e=>getComputedStyle(e).backgroundColor),'rgb(244, 244, 245)');
 await ownerPage.screenshot({path:'design-captures/owner-mobile.png'});
 await ownerPage.evaluate(()=>{document.documentElement.dataset.theme='dark';localStorage.setItem('scolia.web.theme','dark');});
 assert.equal(await ownerPage.locator('.owner-shell').evaluate(e=>getComputedStyle(e).backgroundColor),'rgb(0, 0, 0)');
 await ownerPage.screenshot({path:'design-captures/owner-mobile-dark.png'});
 await ownerPage.evaluate(()=>{document.documentElement.dataset.theme='light';localStorage.setItem('scolia.web.theme','light');});
 await ownerPage.getByRole('navigation',{name:'Navigation mobile'}).getByRole('button',{name:'Écoles'}).click();
 await ownerPage.getByRole('button',{name:'Type: Tous les types'}).click();await ownerPage.getByRole('dialog',{name:'Type'}).getByRole('radio',{name:'ITM',exact:true}).click();await ownerPage.getByRole('button',{name:'Type: ITM'}).waitFor();assert.equal(await ownerPage.locator('.scolia-picker[open]').count(),0);

 const ownerSearch=ownerPage.getByRole('textbox',{name:'Rechercher un établissement'});
 const searchFocus=async input=>{await input.focus();const style=await input.evaluate(e=>{const i=getComputedStyle(e),p=getComputedStyle(e.parentElement);return {inner:i.outlineStyle,outer:p.outlineStyle,width:p.outlineWidth,weight:i.fontWeight,placeholder:getComputedStyle(e,'::placeholder').fontWeight};});assert.equal(style.inner,'none');assert.equal(style.outer,'solid');assert.equal(style.width,'2px');assert.equal(style.weight,'400');assert.equal(style.placeholder,'400');};
 await ownerPage.locator('.owner-search>svg').click();assert.equal(await ownerSearch.evaluate(e=>e===document.activeElement),true);
 await searchFocus(ownerSearch);const initialSearchBox=await ownerSearch.boundingBox();const initialResultsBox=await ownerPage.locator('.owner-resultbar').boundingBox();await ownerSearch.fill('aucun-resultat-fixture');const typedSearchBox=await ownerSearch.boundingBox();const typedResultsBox=await ownerPage.locator('.owner-resultbar').boundingBox();assert.ok(Math.abs(initialSearchBox.width-typedSearchBox.width)<1,'search text area must not jump');assert.ok(Math.abs(initialResultsBox.y-typedResultsBox.y)<1,'result bar must not jump');await ownerPage.getByRole('heading',{name:'Aucun résultat'}).waitFor();await ownerPage.getByRole('button',{name:'Effacer la recherche'}).click();assert.equal(await ownerSearch.inputValue(),'');assert.equal(await ownerSearch.evaluate(e=>e===document.activeElement),true);
 await ownerSearch.fill(school.slug);await ownerSearch.press('Escape');assert.equal(await ownerSearch.inputValue(),'');
 await ownerPage.getByRole('button',{name:'Tout effacer'}).click();await ownerPage.getByRole('button',{name:'Type: Tous les types'}).waitFor();
 await ownerSearch.fill(school.slug);await searchFocus(ownerSearch);await noOverflow(ownerPage);await ownerPage.screenshot({path:'design-captures/owner-search-focus-mobile.png'});
 await ownerPage.evaluate(()=>{document.documentElement.dataset.theme='dark';localStorage.setItem('scolia.web.theme','dark');});await searchFocus(ownerSearch);await ownerPage.screenshot({path:'design-captures/owner-search-focus-dark.png'});
 await ownerPage.evaluate(()=>{document.documentElement.dataset.theme='light';localStorage.setItem('scolia.web.theme','light');});await ownerSearch.press('Enter');assert.equal(await ownerSearch.evaluate(e=>e===document.activeElement),false);

 const card=ownerPage.locator('.owner-school');await card.getByRole('heading',{name:school.institution_name}).waitFor();
 await card.getByText('Gérer l’accès',{exact:true}).click();await card.getByRole('button',{name:'Passer en lecture seule'}).click();
 await ownerPage.getByRole('dialog').getByRole('button',{name:'Annuler'}).click();assert.equal(await ownerPage.getByRole('dialog').count(),0);
 await noOverflow(ownerPage);await ownerPage.screenshot({path:'design-captures/owner-schools-mobile.png'});
 await ownerPage.getByRole('navigation',{name:'Navigation mobile'}).getByRole('button',{name:'Activité'}).click();
 await ownerPage.getByRole('heading',{name:'Journal d’activité'}).waitFor();
 await ownerPage.getByRole('button',{name:'Catégorie: Toutes les opérations'}).click();await ownerPage.getByRole('dialog',{name:'Catégorie'}).getByRole('radio',{name:'Accès des établissements'}).click();await ownerPage.getByRole('button',{name:'Catégorie: Accès des établissements'}).waitFor();
 await searchFocus(ownerPage.getByRole('textbox',{name:'Rechercher une opération'}));await ownerPage.getByRole('textbox',{name:'Rechercher une opération'}).fill('aucun-resultat-fixture');await ownerPage.getByRole('heading',{name:'Aucune opération'}).waitFor();await ownerPage.getByRole('button',{name:'Réinitialiser les filtres'}).click();await ownerPage.screenshot({path:'design-captures/owner-activity-mobile.png'});
 await ownerPage.getByRole('navigation',{name:'Navigation mobile'}).getByRole('button',{name:'Écoles'}).click();assert.equal(await ownerSearch.inputValue(),school.slug,'returning to schools preserves search');await ownerPage.getByRole('button',{name:'Tout effacer'}).click();assert.equal(await ownerSearch.inputValue(),'');
 await ownerPage.getByRole('navigation',{name:'Navigation mobile'}).getByRole('button',{name:'Compte'}).click();await ownerPage.getByRole('heading',{name:'Compte et sécurité'}).waitFor();await ownerPage.getByText('Authentification à deux facteurs',{exact:true}).waitFor();await noOverflow(ownerPage);await ownerPage.screenshot({path:'design-captures/owner-account-mobile.png'});
 await ownerPage.setViewportSize({width:1280,height:850});await ownerPage.getByRole('navigation',{name:'Administration',exact:true}).getByRole('button',{name:'Vue d’ensemble'}).click();
 await noOverflow(ownerPage);await ownerPage.screenshot({path:'design-captures/owner-desktop.png'});await ownerPage.getByRole('navigation',{name:'Administration',exact:true}).getByRole('button',{name:'Établissements'}).click();await searchFocus(ownerPage.getByRole('textbox',{name:'Rechercher un établissement'}));await noOverflow(ownerPage);
 await ownerPage.close();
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
