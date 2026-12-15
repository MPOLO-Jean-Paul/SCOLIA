import assert from 'node:assert/strict';
import {chromium} from 'playwright';
if(process.env.SCOLIA_TEST_DATABASE!=='disposable')throw Error('Disposable test DB required');
const origin=process.env.TEST_ORIGIN||'http://localhost:3000';
const browser=await chromium.launch({headless:true});
async function login(page){
 await page.goto(origin);
 await page.getByLabel('Identifiant de l’établissement').fill('test-institution-b');
 await page.getByLabel('Adresse e-mail').fill('b@example.test');
 await page.getByLabel('Mot de passe',{exact:true}).fill('Synthetic-Test-Password-2026!');
 await page.getByRole('button',{name:'Se connecter',exact:true}).click();
 await page.getByRole('heading',{name:'Tableau de bord',exact:true}).waitFor();
}
async function noOverflow(page){assert.ok(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth+1),'Unexpected horizontal page overflow');}
try{
 const desktop=await browser.newPage({viewport:{width:1440,height:900}});
 await login(desktop);
 await desktop.getByRole('tab',{name:'Apprenants',exact:true}).click();
 await desktop.getByRole('tabpanel').getByRole('link',{name:'Dossiers et inscriptions',exact:true}).click();
 await desktop.getByRole('heading',{name:'Apprenants',exact:true}).waitFor();await noOverflow(desktop);
 await desktop.getByRole('tab',{name:'Apprenants',exact:true}).click();
 await desktop.getByRole('tabpanel').getByRole('link',{name:'Inscrire',exact:true}).click();
 await desktop.locator('#nouvelle-inscription[open]').waitFor();
 assert.equal(await desktop.locator('.identity-form .form-fields').evaluate(e=>getComputedStyle(e).gridTemplateColumns.split(' ').length),2);
 await desktop.getByRole('tab',{name:'Finances',exact:true}).click();
 await desktop.getByRole('tabpanel').getByRole('link',{name:'Encaissements',exact:true}).click();
 await desktop.getByRole('heading',{name:'Encaissements',exact:true}).waitFor();
 await noOverflow(desktop);
 await desktop.getByRole('button',{name:'Réduire le ruban'}).click();
 assert.equal(await desktop.getByRole('tabpanel').count(),0);
 await desktop.getByRole('button',{name:'Afficher le ruban'}).click();
 await desktop.getByRole('button',{name:'Rechercher une commande'}).click();
 await desktop.getByRole('textbox',{name:'Filtrer les commandes'}).fill('examens');
 await desktop.getByRole('dialog',{name:'Recherche de commandes'}).getByRole('link',{name:'Cartes d’examens'}).click();
 await desktop.getByRole('heading',{name:'Cartes d’accès aux examens'}).waitFor();
 await desktop.close();
 const phone=await browser.newPage({viewport:{width:360,height:800},isMobile:true,hasTouch:true});
 await login(phone);await noOverflow(phone);
 const trigger=phone.getByRole('button',{name:'Ouvrir le menu'});await trigger.click();
 const menu=phone.getByRole('dialog',{name:'Navigation principale'});await menu.waitFor();
 const bounds=await menu.boundingBox();assert.ok(bounds&&bounds.y===0&&bounds.height>=790&&bounds.width>=359);
 await phone.keyboard.press('Escape');await menu.waitFor({state:'hidden'});assert.ok(await trigger.evaluate(e=>e===document.activeElement));
 await trigger.click();await menu.getByRole('link',{name:'Inscrire',exact:true}).click();
 await phone.locator('#nouvelle-inscription[open]').waitFor();await noOverflow(phone);
 assert.equal(await phone.locator('.identity-form .form-fields').evaluate(e=>getComputedStyle(e).gridTemplateColumns.split(' ').length),1);
 await trigger.click();await menu.getByRole('link',{name:'Personnel et pointage'}).click();
 await phone.getByRole('heading',{name:'Personnel et pointage'}).waitFor();await noOverflow(phone);
 await phone.getByRole('button',{name:/Thème :/}).click();await phone.getByRole('button',{name:/Thème :/}).click();
 assert.equal(await phone.locator('html').getAttribute('data-theme'),'dark');
 await phone.reload();await phone.waitForFunction(()=>document.documentElement.dataset.theme==='dark');
 await trigger.click();await menu.getByRole('button',{name:'Se déconnecter'}).click();
 await phone.getByRole('heading',{name:'Connexion',exact:true}).waitFor();
 await phone.close();console.log('Responsive navigation and theme checks passed');
}finally{await browser.close();}
