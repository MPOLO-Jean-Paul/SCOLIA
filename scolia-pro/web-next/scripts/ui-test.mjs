import assert from 'node:assert/strict';
import {chromium} from 'playwright';
import {mkdirSync,writeFileSync} from 'node:fs';
mkdirSync('design-captures',{recursive:true});
async function capture(page,name){await page.evaluate(()=>document.fonts.ready);await page.screenshot({path:'design-captures/'+name+'.png',animations:'disabled'});}
if(process.env.SCOLIA_TEST_DATABASE!=='disposable')throw Error('Disposable test DB required');
const origin=process.env.TEST_ORIGIN||'http://localhost:3000';
const browser=await chromium.launch({headless:true});
async function login(page){
 await page.goto(origin);
 await page.getByRole('heading',{name:'Connexion',exact:true}).waitFor();
 await page.locator('.startup-screen').waitFor({state:'hidden'});assert.equal(await page.locator('.access-brand img').count(),1);
 await noOverflow(page);await capture(page,page.viewportSize().width>820?'07-windows-connexion':'08-android-connexion');
 await page.getByRole('button',{name:'Afficher le mot de passe',exact:true}).click();assert.equal(await page.locator('input[name=password]').getAttribute('type'),'text');await page.getByRole('button',{name:'Masquer le mot de passe',exact:true}).click();assert.equal(await page.locator('input[name=password]').getAttribute('type'),'password');
 await page.getByLabel('Identifiant de l’établissement').fill('test-institution-b');
 await page.getByLabel('Adresse e-mail').fill('b@example.test');
 await page.getByLabel('Mot de passe',{exact:true}).fill('Synthetic-Test-Password-2026!');
 await page.getByRole('button',{name:'Se connecter',exact:true}).click();
 await page.getByRole('heading',{name:'Tableau de bord',exact:true}).waitFor();
}
async function noOverflow(page){assert.ok(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth+1),'Unexpected horizontal page overflow');}
try{
 // Hold the actual hydration scripts to exercise the launch screen, not an artificial application delay.
 const launch=await browser.newPage({viewport:{width:390,height:844},isMobile:true,hasTouch:true,colorScheme:'dark',reducedMotion:'reduce'});
 let releaseScripts;const scriptsGate=new Promise(resolve=>{releaseScripts=resolve;});
 await launch.route(/\/_next\/static\/.*\.js(?:\?|$)/,async route=>{await scriptsGate;await route.continue();});
 try{
  await launch.goto(origin,{waitUntil:'commit'});
  await launch.getByRole('status',{name:'Démarrage de SCOLIA Pro'}).waitFor();
  assert.equal(await launch.locator('.startup-dot').count(),3);
  assert.equal(await launch.locator('.startup-dot').first().evaluate(e=>getComputedStyle(e).animationName),'none');
  await capture(launch,'26-android-demarrage');
 }finally{releaseScripts();await launch.unrouteAll({behavior:'wait'});}
 await launch.locator('.startup-screen').waitFor({state:'hidden'});
 await launch.getByRole('heading',{name:'Connexion',exact:true}).waitFor();
 assert.equal(await launch.locator('.access-brand img').count(),1);
 assert.equal(await launch.locator('.native-access').evaluate(e=>getComputedStyle(e).backgroundColor),'rgb(0, 0, 0)');
 assert.equal(await launch.locator('input[name=password]').getAttribute('placeholder'),'Votre mot de passe');
 await noOverflow(launch);await capture(launch,'27-android-connexion-native-sombre');
 await launch.emulateMedia({colorScheme:'light'});await launch.setViewportSize({width:320,height:600});await noOverflow(launch);await capture(launch,'28-android-connexion-native-clair');await launch.close();
 const configuration=await browser.newPage({viewport:{width:360,height:740},isMobile:true,hasTouch:true});
 await configuration.goto(origin);await configuration.locator('.startup-screen').waitFor({state:'hidden'});
 assert.equal(await configuration.locator('.access-label-hidden .access-sr-only').count(),3);
 assert.equal(await configuration.getByRole('checkbox',{name:/Rester connecté/}).isChecked(),false);
 await configuration.getByRole('link',{name:'Configuration',exact:true}).click();
 await configuration.getByRole('heading',{name:'Configuration',exact:true}).waitFor();
 await configuration.getByLabel('Code de configuration',{exact:true}).fill('A'.repeat(43));
 await configuration.getByLabel('Identifiant de l’établissement',{exact:true}).fill('ui-setup-fixture');
 await configuration.getByLabel('Nom de l’établissement',{exact:true}).fill('École UI fictive');
 await configuration.getByLabel('Type d’établissement',{exact:true}).selectOption('ITM');
 await configuration.getByLabel('Nom complet de l’administrateur',{exact:true}).fill('Admin UI fictif');
 await configuration.getByLabel('Adresse e-mail',{exact:true}).fill('ui-setup@example.test');
 await configuration.getByLabel('Mot de passe',{exact:true}).fill('Synthetic-Test-Password-2026!');
 await configuration.getByLabel('Confirmer le mot de passe',{exact:true}).fill('Synthetic-Test-Password-2026!');
 await noOverflow(configuration);await capture(configuration,'29-android-configuration');
 await configuration.getByRole('button',{name:'Créer mon établissement',exact:true}).click();
 await configuration.getByRole('heading',{name:'Connexion',exact:true}).waitFor();
 await configuration.getByLabel('Identifiant de l’établissement',{exact:true}).fill('ui-setup-fixture');
 await configuration.getByLabel('Adresse e-mail',{exact:true}).fill('ui-setup@example.test');
 await configuration.getByLabel('Mot de passe',{exact:true}).fill('Synthetic-Test-Password-2026!');
 await configuration.getByRole('checkbox',{name:/Rester connecté/}).check();
 await configuration.getByRole('button',{name:'Se connecter',exact:true}).click();
 await configuration.getByRole('heading',{name:'Tableau de bord',exact:true}).waitFor();
 await configuration.close();
 const desktop=await browser.newPage({viewport:{width:1440,height:900}});
 await login(desktop);
 await desktop.emulateMedia({colorScheme:'light'});assert.equal(await desktop.locator('html').evaluate(e=>getComputedStyle(e).getPropertyValue('--blue').trim().toUpperCase()),'#005FB8');
 await desktop.getByRole('complementary',{name:'Volet de navigation'}).waitFor();
 const overview=desktop.getByRole('region',{name:'Indicateurs du tableau de bord'});
 assert.ok(await overview.locator('.dash-heading').evaluate(e=>e.getBoundingClientRect().top<e.parentElement.querySelector('.quick-actions').getBoundingClientRect().top));
 assert.equal(await overview.locator('.dashboard-section').count(),2);
 await noOverflow(desktop);await capture(desktop,'01-windows-accueil-clair');
 await desktop.getByRole('button',{name:'Masquer le volet'}).click();assert.equal(await desktop.getByRole('complementary',{name:'Volet de navigation'}).count(),0);await desktop.getByRole('button',{name:'Afficher le volet'}).click();
 await desktop.getByRole('tab',{name:'Apprenants',exact:true}).click();
 await desktop.getByRole('tabpanel').getByRole('link',{name:'Dossiers et inscriptions',exact:true}).click();
 await desktop.getByRole('heading',{name:'Apprenants',exact:true}).waitFor();await noOverflow(desktop);
 await desktop.getByRole('tab',{name:'Apprenants',exact:true}).click();
 await desktop.getByRole('tabpanel').getByRole('link',{name:'Inscrire',exact:true}).click();
 await desktop.locator('#nouvelle-inscription[open]').waitFor();
 const sidebarNav=desktop.getByRole('complementary',{name:'Volet de navigation'});
 await sidebarNav.getByRole('link',{name:'Inscrire',exact:true}).and(sidebarNav.locator('[aria-current=page]')).waitFor();
 assert.equal(await sidebarNav.locator('[aria-current=page]').count(),1);
 assert.ok(await desktop.locator('.identity-form .form-fields').evaluate(e=>{const a=e.children[0].getBoundingClientRect(),b=e.children[1].getBoundingClientRect();return Math.abs(a.y-b.y)<2&&b.x>a.x;}));
 await desktop.getByRole('tab',{name:'Finances',exact:true}).click();
 await desktop.getByRole('tabpanel').getByRole('link',{name:'Encaissements',exact:true}).click();
 await desktop.getByRole('heading',{name:'Encaissements',exact:true}).waitFor();
 await noOverflow(desktop);await capture(desktop,'02-windows-encaissements');
 const recoveryLink=desktop.getByRole('tabpanel').getByRole('link',{name:'Recouvrement',exact:true});
 let releaseNavigation;const navigationGate=new Promise(resolve=>{releaseNavigation=resolve;});
 const recoveryRoute=url=>url.pathname==='/finance/suivi';
 await desktop.route(recoveryRoute,async route=>{await navigationGate;await route.continue();});
 try{
  await recoveryLink.click();
  await desktop.getByRole('tabpanel').locator('.navigation-pending').filter({hasText:'Chargement…'}).waitFor();
  releaseNavigation();
  await desktop.waitForURL('**/finance/suivi');
 }finally{releaseNavigation();await desktop.unrouteAll({behavior:'wait'});}
 await desktop.getByRole('button',{name:'Actualiser',exact:true}).waitFor();
 assert.equal(await desktop.getByRole('button',{name:'Actualiser',exact:true}).getAttribute('aria-busy'),'false');
 await sidebarNav.getByRole('link',{name:'Recouvrement',exact:true}).and(sidebarNav.locator('[aria-current=page]')).waitFor();
 assert.equal(await sidebarNav.locator('[aria-current=page]').count(),1);
 await desktop.getByRole('tabpanel').getByRole('link',{name:'Encaissements',exact:true}).click();
 await desktop.getByRole('heading',{name:'Encaissements',exact:true}).waitFor();
 await desktop.getByRole('textbox',{name:'Rechercher un apprenant'}).fill('BONLY-TEST');
 await desktop.getByRole('button',{name:'Rechercher',exact:true}).click();
 await desktop.locator('.cashier-result').first().waitFor();assert.equal(await desktop.locator('.cashier-result').count(),1);
 const financeSteps=desktop.getByRole('list',{name:'Parcours d’encaissement'});await financeSteps.locator('[aria-current=step]').filter({hasText:'Choisir l’apprenant'}).waitFor();await desktop.locator('.cashier-result').first().click();await desktop.locator('.cashier-selected').waitFor();await financeSteps.locator('[aria-current=step]').filter({hasText:'Préparer le versement'}).waitFor();await noOverflow(desktop);await capture(desktop,'09-windows-compte-apprenant');
 await desktop.getByRole('button',{name:'Réduire le ruban'}).click();
 assert.equal(await desktop.getByRole('tabpanel').count(),0);
 await desktop.getByRole('button',{name:'Afficher le ruban'}).click();
 await desktop.getByRole('button',{name:'Rechercher une commande'}).click();
 await desktop.getByRole('textbox',{name:'Filtrer les commandes'}).fill('examens');
 await desktop.getByRole('dialog',{name:'Recherche de commandes'}).getByRole('link',{name:'Cartes d’examens'}).click();
 await desktop.getByRole('heading',{name:'Cartes d’accès aux examens'}).waitFor();
 // Version endpoint reports the actual compilation; a newer response never forces a reload.
 const releaseResponse=await desktop.request.get(origin+'/api/version');assert.equal(releaseResponse.status(),200);const release=await releaseResponse.json();assert.match(release.release,/^[a-f0-9]{16}$/);assert.ok(releaseResponse.headers()['cache-control'].includes('no-store'));
 await desktop.goto(origin+'/autorisations');await desktop.getByRole('heading',{name:'Autorisations de l’application'}).waitFor();await desktop.getByRole('navigation',{name:'Réglages de l’application'}).waitFor();await desktop.getByRole('heading',{name:'Autorisations de cet appareil'}).waitFor();
 await desktop.getByRole('button',{name:'Tester la connexion'}).click();await desktop.getByText('Serveur et base de données disponibles',{exact:true}).waitFor();
 await desktop.route('**/api/version',route=>route.fulfill({json:{release:release.release==='aaaaaaaaaaaaaaaa'?'bbbbbbbbbbbbbbbb':'aaaaaaaaaaaaaaaa'}}));
 await desktop.getByRole('button',{name:'Rechercher une mise à jour'}).click();await desktop.waitForFunction(()=>document.querySelector('[data-testid=release-state]')?.textContent==='Nouvelle version disponible');
 await desktop.getByRole('button',{name:'Installer la mise à jour'}).click();
 assert.equal(await desktop.getByRole('button',{name:'Actualiser maintenant'}).isEnabled(),false);
 await desktop.getByRole('checkbox',{name:'J’ai terminé mes opérations en cours.'}).check();
 assert.equal(await desktop.getByRole('button',{name:'Actualiser maintenant'}).isEnabled(),true);
 await desktop.getByRole('button',{name:'Plus tard'}).click();
 assert.ok(desktop.url().endsWith('/autorisations'));
 // Measure full navigations separately from functional assertions, on synthetic local data.
 await desktop.unroute('**/api/version');
 const samples=[];
 for(const [route,heading] of [['/','Tableau de bord'],['/apprenants','Apprenants'],['/finance','Encaissements']]){
  const started=performance.now();const response=await desktop.goto(origin+route,{waitUntil:'domcontentloaded'});
  assert.equal(response?.status(),200);await desktop.getByRole('heading',{name:heading,exact:true}).waitFor();
  const headingMs=Math.round(performance.now()-started);
  const navigation=await desktop.evaluate(()=>{const n=performance.getEntriesByType('navigation')[0];return n?{ttfb_ms:Math.round(n.responseStart-n.startTime),dom_content_loaded_ms:Math.round(n.domContentLoadedEventEnd),document_transfer_bytes:n.transferSize}:null;});
  samples.push({route,heading_visible_ms:headingMs,...navigation});
 }
 writeFileSync('design-captures/performance-local.txt',JSON.stringify({environment:'CI localhost, synthetic data, desktop Chromium, warm authenticated session, one sample per route; not production performance',samples},null,2)+'\n');
 console.log('Local navigation measurements:',JSON.stringify(samples));
 await desktop.close();
 const phone=await browser.newPage({viewport:{width:360,height:800},isMobile:true,hasTouch:true});
 await phone.goto(origin+'/activation');
 const activationPassword=phone.locator('input[name=password]');
 await activationPassword.fill('short1234');
 assert.equal(await activationPassword.evaluate(e=>e.validity.tooShort),true);
 await phone.locator('#activation-password-hint').getByText('9/12 caractères minimum',{exact:true}).waitFor();
 await activationPassword.fill('Synthetic-Long-2026!');
 assert.equal(await activationPassword.evaluate(e=>e.checkValidity()),true);
 await phone.getByText('longueur suffisante',{exact:false}).waitFor();
 await login(phone);await noOverflow(phone);await phone.emulateMedia({colorScheme:'light'});
 assert.equal(await phone.locator('html').evaluate(e=>getComputedStyle(e).getPropertyValue('--blue').trim().toUpperCase()),'#0061A4');
 await phone.getByRole('navigation',{name:'Onglets mobiles'}).waitFor();await phone.getByRole('heading',{name:'Que souhaitez-vous faire ?'}).waitFor();await capture(phone,'03-android-accueil-clair');
 const mobileActions=phone.locator('.quick-action-grid');assert.equal(await mobileActions.evaluate(e=>getComputedStyle(e).gridTemplateColumns.split(' ').length),2);
 for(const width of [320,390,768,1024]){await phone.setViewportSize({width,height:800});await noOverflow(phone);assert.ok(await mobileActions.evaluate(e=>e.scrollWidth<=e.clientWidth+1));await capture(phone,'24-responsive-'+width);}
 await phone.setViewportSize({width:360,height:800});
 const trigger=phone.getByRole('button',{name:'Ouvrir le menu'});await trigger.click();
 const menu=phone.getByRole('dialog',{name:'Navigation principale'});await menu.waitFor();
 // Regression: no clipping of the first group by the identity header, including after scrolling and reopening.
 async function assertDrawerLayout(){
  const result=await menu.evaluate(d=>{
   const header=d.querySelector('.dialog-heading').getBoundingClientRect(),user=d.querySelector('.drawer-user').getBoundingClientRect(),body=d.querySelector('.drawer-body'),list=body.getBoundingClientRect(),footer=d.querySelector('.drawer-footer').getBoundingClientRect(),first=body.querySelector('.nav-group-toggle').getBoundingClientRect();
   return {top:body.scrollTop,outer:d.scrollTop,header:header.bottom,userTop:user.top,user:user.bottom,listTop:list.top,listBottom:list.bottom,footer:footer.top,firstTop:first.top,firstBottom:first.bottom};
  });
  assert.ok(result.header<=result.userTop+1&&result.user<=result.listTop+1&&result.listBottom<=result.footer+1,JSON.stringify(result));
  assert.equal(result.top,0);assert.equal(result.outer,0);
  assert.ok(result.firstTop>=result.listTop-1&&result.firstBottom<=result.listBottom+1,JSON.stringify(result));
 }
 await assertDrawerLayout();
 const navGroups=menu.locator('.drawer-body>.nav-group');
 assert.ok(await navGroups.first().evaluate(e=>getComputedStyle(e).borderTopWidth==='0px'&&getComputedStyle(e).borderBottomWidth==='1px'));
 await capture(phone,'04-android-menu-clair');
 const bounds=await menu.boundingBox();assert.ok(bounds&&bounds.y===0&&bounds.height>=790&&bounds.width>=359);
 await phone.keyboard.press('Escape');await menu.waitFor({state:'hidden'});assert.ok(await trigger.evaluate(e=>e===document.activeElement));
 const bottomMenu=phone.getByRole('button',{name:'Menu mobile',exact:true});await bottomMenu.click();await menu.waitFor();await assertDrawerLayout();
 await menu.locator('.drawer-body').evaluate(e=>e.scrollTop=e.scrollHeight);
 const finalGroup=menu.getByRole('button',{name:'Administration',exact:true});
 assert.ok(await finalGroup.evaluate(e=>{const r=e.getBoundingClientRect(),b=e.closest('.drawer-body').getBoundingClientRect();return r.top>=b.top-1&&r.bottom<=b.bottom+1;}));
 await phone.keyboard.press('Escape');await menu.waitFor({state:'hidden'});assert.ok(await bottomMenu.evaluate(e=>e===document.activeElement));
 await phone.setViewportSize({width:360,height:600});await phone.emulateMedia({colorScheme:'dark'});
 await trigger.click();await menu.waitFor();await assertDrawerLayout();await capture(phone,'21-android-menu-compact-sombre');
 await menu.locator('.drawer-body').evaluate(e=>e.scrollTop=e.scrollHeight);await phone.keyboard.press('Escape');await menu.waitFor({state:'hidden'});
 await trigger.click();await menu.waitFor();await assertDrawerLayout();
 await phone.keyboard.press('Escape');await menu.waitFor({state:'hidden'});await phone.setViewportSize({width:360,height:800});await phone.emulateMedia({colorScheme:'light'});
 await trigger.click();const learnerGroup=menu.getByRole('button',{name:'Apprenants',exact:true});assert.equal(await learnerGroup.getAttribute('aria-expanded'),'false');await learnerGroup.click();assert.equal(await learnerGroup.getAttribute('aria-expanded'),'true');await learnerGroup.click();assert.equal(await menu.getByRole('link',{name:'Inscrire',exact:true}).isVisible(),false);await learnerGroup.click();await menu.getByRole('link',{name:'Inscrire',exact:true}).click();
 await phone.locator('#nouvelle-inscription[open]').waitFor();await noOverflow(phone);
 const identity=phone.locator('#nouvelle-inscription .identity-form');
 const parentPhone=identity.locator('input[name=guardian_phone]');
 const secondPhone=identity.locator('input[name=guardian_phone2]');
 assert.equal(await parentPhone.getAttribute('inputmode'),'numeric');
 await parentPhone.fill('123456789');assert.equal(await parentPhone.evaluate(e=>e.validity.patternMismatch),true);
 await parentPhone.fill('0991234567');assert.equal(await parentPhone.evaluate(e=>e.checkValidity()),true);
 await secondPhone.fill('');assert.equal(await secondPhone.evaluate(e=>e.checkValidity()),true);
 await secondPhone.fill('abcdefghij');assert.equal(await secondPhone.evaluate(e=>e.validity.patternMismatch),true);
 await parentPhone.fill('');await secondPhone.fill('');
 assert.ok(await phone.locator('.identity-form .form-fields').evaluate(e=>{const a=e.children[0].getBoundingClientRect(),b=e.children[1].getBoundingClientRect();return Math.abs(a.x-b.x)<2&&b.y>a.y;}));
 await capture(phone,'05-android-inscription');
 await phone.goto(origin+'/apprenants');
 const searchPanel=phone.locator('details').filter({has:phone.locator('summary').filter({hasText:'Recherche nominative'})});
 assert.equal(await searchPanel.evaluate(e=>e.open),true);
 const nameInput=searchPanel.getByRole('textbox',{name:'Nom, prénom, code ou téléphone'});
 assert.equal(await searchPanel.getByRole('button',{name:'Rechercher',exact:true}).isEnabled(),false);
 let releaseOld;const oldResponse=new Promise(resolve=>{releaseOld=resolve;});let oldStarted;
 const oldRequest=new Promise(resolve=>{oldStarted=resolve;});
 await phone.route('**/api/learner-search',async route=>{
  const query=route.request().postDataJSON().q;
  if(query==='ANCIEN-TEST'){oldStarted();await oldResponse;}
  try{await route.fulfill({json:{items:[{id:'synthetic-search',nom:query==='ANCIEN-TEST'?'ANCIEN':'NOUVEAU',postnom:'TEST',prenom:'Fictif',anonymous_code:'TEST',promotion:'TEST'}],more:false}});}catch{}
 });
 try{
  await nameInput.fill('ANCIEN-TEST');await searchPanel.getByRole('button',{name:'Rechercher',exact:true}).click();await oldRequest;
  await nameInput.fill('NOUVEAU-TEST');await searchPanel.getByRole('button',{name:'Rechercher',exact:true}).click();
  const results=searchPanel.getByRole('region',{name:'Résultats de la recherche nominative'});
  await results.getByRole('link',{name:/NOUVEAU TEST Fictif/}).waitFor();
  assert.equal(await results.locator('.learner-desktop').isVisible(),false);
  assert.equal(await results.locator('.learner-phone .student-card').count(),1);
  releaseOld();
  await searchPanel.getByRole('button',{name:'Effacer',exact:true}).click();
  assert.equal(await nameInput.inputValue(),'');assert.equal(await results.count(),0);
 }finally{releaseOld();await phone.unroute('**/api/learner-search');}
 await phone.goto(origin+'/apprenants');await phone.getByRole('link',{name:'Nouvelle inscription',exact:true}).waitFor();await phone.getByRole('region',{name:'Liste des dossiers'}).locator('.student-card').first().waitFor();assert.equal(await phone.locator('.learner-desktop').isVisible(),false);await noOverflow(phone);await capture(phone,'10-android-apprenants');await phone.locator('.student-card').first().click();await phone.getByRole('heading',{name:'Compte de l’année'}).waitFor();await phone.getByRole('navigation',{name:'Rubriques du dossier'}).getByRole('link',{name:'Compte',exact:true}).click();await phone.waitForURL(url=>url.hash==='#compte');assert.equal(await phone.locator('#compte').count(),1);await noOverflow(phone);const avatar=await phone.locator('.student-title .student-avatar').boundingBox();assert.ok(avatar&&Math.abs(avatar.width-avatar.height)<1&&avatar.width<=48,'Student avatar must remain circular');await capture(phone,'12-android-dossier');
 await phone.goto(origin+'/finance?q=BONLY-TEST');await phone.locator('.cashier-result').first().click();await phone.locator('.cashier-selected').waitFor();await noOverflow(phone);await capture(phone,'11-android-encaisser');await phone.getByRole('link',{name:'Préparer le versement',exact:true}).click();await phone.waitForURL(url=>url.hash==='#compte');assert.ok(await phone.locator('#compte').evaluate(e=>{const r=e.getBoundingClientRect(),c=document.getElementById('scolia-content').getBoundingClientRect();return r.top>=c.top-2&&r.top<c.bottom;}));await capture(phone,'25-android-versement-direct');const payForm=phone.locator('.cashier-payment');if(await payForm.count()){await payForm.getByRole('checkbox').first().check();await payForm.getByRole('button',{name:'Utiliser le total sélectionné'}).click();assert.ok(await payForm.getByRole('button',{name:'Encaisser',exact:true}).isEnabled());const amountInput=payForm.getByRole('textbox',{name:/Montant/});const originalAmount=await amountInput.inputValue();const frenchAmount=originalAmount.includes(',')?originalAmount:originalAmount+',00';await amountInput.fill(frenchAmount);assert.ok(await payForm.getByRole('button',{name:'Encaisser',exact:true}).isEnabled());await amountInput.fill('0,00');assert.equal(await payForm.getByRole('button',{name:'Encaisser',exact:true}).isEnabled(),false);await amountInput.fill(originalAmount);await payForm.getByRole('checkbox').first().uncheck();assert.equal(await payForm.getByRole('button',{name:'Encaisser',exact:true}).isEnabled(),false);}await phone.goto(origin+'/finance/suivi?q=BONLY-TEST');await phone.locator('.monthly-card').first().waitFor();assert.equal(await phone.locator('.finance-status-grid>div').count(),6);await noOverflow(phone);await capture(phone,'13-android-suivi-mensuel');await phone.goto(origin+'/finance/caisse');await phone.getByRole('heading',{name:'Caisse et dépenses',exact:true}).waitFor();assert.equal(await phone.locator('.cash-expected').count(),1);assert.equal(await phone.locator('.cash-workspace .dash-metric').count(),4);await noOverflow(phone);await capture(phone,'23-android-caisse');
 await phone.goto(origin+'/pedagogie');await phone.getByRole('heading',{name:'Enseignants et cours'}).waitFor();assert.equal(await phone.locator('.academic-overview>div').count(),4);await phone.getByRole('link',{name:'Délibérations et résultats',exact:true}).waitFor();await noOverflow(phone);await capture(phone,'14-android-pedagogie');
 await phone.goto(origin+'/pedagogie/resultats');await phone.getByRole('region',{name:'Parcours de délibération'}).waitFor();await phone.getByRole('heading',{name:'Promotion et période',exact:true}).waitFor();await phone.getByRole('heading',{name:'Feuille des résultats',exact:true}).waitFor();assert.equal(await phone.locator('.academic-steps [aria-current=step]').textContent(),'1Choisir la promotion');await noOverflow(phone);await capture(phone,'15-android-deliberation');
 await phone.goto(origin+'/apprenants?new=1');await phone.locator('#nouvelle-inscription[open]').waitFor();
 const before=(await phone.locator('.app-chrome').boundingBox()).y;
 await phone.locator('.shell-content').evaluate(e=>e.scrollTop=e.scrollHeight);assert.equal((await phone.locator('.app-chrome').boundingBox()).y,before);
 assert.equal(await phone.locator('.shell-content').evaluate(e=>getComputedStyle(e).overflowY),'auto');
 assert.ok(!(await phone.locator('.app-shell').evaluate(e=>getComputedStyle(e).touchAction)).includes('pinch-zoom'));
 await trigger.click();const staffGroup=menu.getByRole('button',{name:'Personnel',exact:true});if(await staffGroup.getAttribute('aria-expanded')==='false')await staffGroup.click();await menu.getByRole('link',{name:'Personnel et pointage'}).click();
 await phone.getByRole('heading',{name:'Personnel et pointage'}).waitFor();assert.equal(await phone.locator('.staff-workspace .academic-overview>div').count(),3);await phone.getByRole('heading',{name:'Sélectionner un dossier'}).waitFor();await noOverflow(phone);await capture(phone,'16-android-personnel-guide');
 await phone.goto(origin+'/personnel/paie');await phone.getByRole('region',{name:'Parcours de la paie'}).waitFor();assert.equal(await phone.locator('.payroll-workspace .academic-overview>div').count(),3);await phone.getByRole('heading',{name:'Mois et personnel'}).waitFor();await noOverflow(phone);await capture(phone,'17-android-paie');
 await phone.goto(origin+'/vie-scolaire');await phone.getByRole('heading',{name:'Promotion et date',exact:true}).waitFor();await phone.getByRole('navigation',{name:'Vie scolaire'}).getByRole('link',{name:'Discipline'}).click();await phone.waitForURL('**/vie-scolaire?*view=discipline');await phone.getByRole('navigation',{name:'Vie scolaire'}).getByRole('link',{name:'Bilan 30 jours'}).click();await phone.waitForURL('**/vie-scolaire?*view=bilan');await noOverflow(phone);await capture(phone,'18-android-vie-scolaire');await phone.goto(origin+'/examens');await phone.getByRole('region',{name:'Préparer les cartes'}).waitFor();await phone.getByRole('heading',{name:'Choisir une session',exact:true}).waitFor();await phone.getByRole('link',{name:'Vérifier une carte',exact:true}).waitFor();await noOverflow(phone);await capture(phone,'19-android-examens');await phone.goto(origin+'/verification');await phone.getByRole('button',{name:'Scanner un QR Code'}).waitFor();await phone.getByRole('heading',{name:'Choisir une méthode',exact:true}).waitFor();await noOverflow(phone);await capture(phone,'20-android-verification');await phone.getByLabel('Référence QR').fill('SCOLIA-EXAM:00000000000000000000000000000000');await phone.getByRole('button',{name:'Vérifier',exact:true}).click();await phone.getByRole('region',{name:'Résultat du contrôle'}).getByText('Document introuvable ou accès non autorisé.').waitFor();await noOverflow(phone);await phone.goto(origin+'/personnel');await phone.getByRole('heading',{name:'Personnel et pointage'}).waitFor();
 await phone.getByRole('button',{name:/Thème :/}).click();await phone.getByRole('button',{name:/Thème :/}).click();
 assert.equal(await phone.locator('html').getAttribute('data-theme'),'dark');
 await phone.reload();await phone.waitForFunction(()=>document.documentElement.dataset.theme==='dark');
 assert.equal(await phone.locator('html').evaluate(e=>getComputedStyle(e).getPropertyValue('--blue').trim().toUpperCase()),'#9ECAFF');await capture(phone,'06-android-personnel-sombre');
 // Test offline retry in a live authenticated synthetic session.
 await phone.evaluate(()=>navigator.serviceWorker.ready);await phone.waitForFunction(()=>!!navigator.serviceWorker.controller);
 const retryTarget=origin+'/finance/suivi?q=BONLY-TEST';
 await phone.context().setOffline(true);
 try{
  const offline=await phone.goto(retryTarget);
  assert.equal(offline?.status(),503);
  await phone.getByRole('heading',{name:'Connexion indisponible'}).waitFor();
  assert.equal(await phone.locator('.monthly-card').count(),0);
  const retry=phone.getByRole('link',{name:'Réessayer cette page'});
  assert.equal(await retry.getAttribute('href'),retryTarget);
  await phone.context().setOffline(false);
  await retry.click();
  await phone.locator('.monthly-card').first().waitFor();
  assert.equal(phone.url(),retryTarget);
 }finally{await phone.context().setOffline(false);}
 await trigger.click();await menu.getByRole('button',{name:'Se déconnecter'}).click();
 await phone.getByRole('heading',{name:'Connexion',exact:true}).waitFor();
 await phone.evaluate(()=>navigator.serviceWorker.ready);await phone.waitForFunction(()=>!!navigator.serviceWorker.controller);
 await phone.context().setOffline(true);await phone.goto(origin+'/autorisations');await phone.getByRole('heading',{name:'Connexion indisponible'}).waitFor();await phone.context().setOffline(false);
 await phone.close();
 // Fresh institution setup through real UI; separate from existing fixtures.
 const setup=await browser.newPage({viewport:{width:360,height:700},isMobile:true,hasTouch:true});
 await setup.goto(origin);
 await setup.getByLabel('Identifiant de l’établissement').fill('onboarding-fixture');
 await setup.getByLabel('Adresse e-mail').fill('onboarding@example.test');
 await setup.getByLabel('Mot de passe',{exact:true}).fill('Synthetic-Test-Password-2026!');
 await setup.getByRole('button',{name:'Se connecter',exact:true}).click();
 await setup.getByRole('link',{name:/Configurer l’année scolaire/}).click();
 const guide=setup.getByRole('region',{name:'Préparation de l’établissement'});
 await guide.locator('[aria-current=step]').filter({hasText:'Créer une année scolaire'}).waitFor();
 await noOverflow(setup);assert.equal(await setup.locator('.settings-workspace .academic-overview>div').count(),4);await capture(setup,'22-android-premiere-configuration');
 const years=setup.locator('#annees-scolaires');
 await years.getByLabel('Année (2026-2027)',{exact:true}).fill('2026-2027');
 await years.getByRole('button',{name:'Créer une année',exact:true}).click();
 await guide.locator('[aria-current=step]').filter({hasText:'Rendre l’année courante'}).waitFor();
 await years.getByRole('button',{name:'Rendre courante',exact:true}).click();
 await guide.locator('[aria-current=step]').filter({hasText:'Créer une promotion active'}).waitFor();
 const promotion=setup.locator('#promotions');
 await promotion.getByLabel('Code (4 caractères)').fill('INF1');
 await promotion.getByLabel('Désignation').fill('Première infirmière fictive');
 await promotion.getByLabel('Mensualité (montant exact)').fill('55000');
 await promotion.getByRole('button',{name:'Créer une promotion',exact:true}).click();
 await guide.locator('[aria-current=step]').filter({hasText:'Inscrire les apprenants'}).waitFor();
 await guide.getByRole('link',{name:'Aller aux inscriptions'}).click();
 await setup.locator('#nouvelle-inscription[open]').waitFor();
 await noOverflow(setup);await setup.close();
 console.log('Responsive navigation, fixed header, offline checks and first-school setup passed');
}finally{await browser.close();}
