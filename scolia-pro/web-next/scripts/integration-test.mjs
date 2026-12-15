// Runs ONLY against the disposable PostgreSQL service provided by CI.
import assert from 'node:assert/strict';
import {randomBytes,createHash} from 'node:crypto';
import pg from 'pg';
if(process.env.SCOLIA_TEST_DATABASE!=='disposable'||!process.env.DATABASE_URL)throw new Error('Disposable test DB required');
const db=new pg.Client({connectionString:process.env.DATABASE_URL});
const origin=process.env.TEST_ORIGIN||'http://localhost:3000';
const password='Synthetic-Test-Password-2026!';
const digest=t=>createHash('sha256').update(t).digest('hex');
async function post(action,body,cookie='',requestOrigin=origin){const res=await fetch(origin+'/api/'+action,{method:'POST',headers:{origin:requestOrigin,'content-type':'application/json',...(cookie?{cookie}:{})},body:JSON.stringify(body),redirect:'manual'});return {status:res.status,body:await res.json(),cookie:res.headers.get('set-cookie')?.split(';')[0]||''};}
async function seed(slug,email){const {rows:[i]}=await db.query("INSERT INTO institutions(slug,name,kind) VALUES($1,$2,'ITM') RETURNING id",[slug,slug]);const code=randomBytes(32).toString('base64url');await db.query("INSERT INTO invitations(token_hash,institution_id,email,role,expires_at) VALUES($1,$2,$3,'admin',now()+interval '1 hour')",[digest(code),i.id,email]);return {id:i.id,code,slug,email};}
await db.connect();
try{
 const health=await fetch(origin+'/api/health');assert.equal(health.status,200);
 const a=await seed('test-institution-a','a@example.test'),b=await seed('test-institution-b','b@example.test');
 for(const i of [a,b]){
  assert.equal((await post('activate',{code:i.code,name:'Admin test',password})).status,200);
  assert.equal((await post('activate',{code:i.code,name:'Replay',password})).status,400);
  const login=await post('login',{slug:i.slug,email:i.email,password});assert.equal(login.status,200);assert.ok(login.cookie);i.cookie=login.cookie;
 }
 assert.equal((await post('login',{slug:b.slug,email:a.email,password})).status,401);
 const year={label:'2026-2027',start_month:'9',month_count:'10',due_day:'6'};
 assert.equal((await post('year-create',year,a.cookie)).status,200);
 assert.equal((await post('year-create',year,a.cookie)).status,409);
 assert.equal((await post('year-create',{...year,due_day:'29'},a.cookie)).status,400);
 const {rows:[y]}=await db.query('SELECT id FROM academic_years WHERE institution_id=$1',[a.id]);
 assert.equal((await post('year-current',{id:y.id},b.cookie)).status,404);
 assert.equal((await post('year-current',{id:y.id},a.cookie)).status,200);
 const periods=await db.query('SELECT month_start::text,due_date::text FROM billing_periods WHERE institution_id=$1 ORDER BY month_start',[a.id]);
 assert.equal(periods.rows.length,10);assert.equal(periods.rows[0].due_date,'2026-10-06');assert.equal(periods.rows[9].due_date,'2027-07-06');
 assert.equal((await post('section-create',{code:'INF',name:'Infirmière'},a.cookie)).status,200);
 const {rows:[sec]}=await db.query('SELECT id FROM sections WHERE institution_id=$1',[a.id]);
 const promo={year_id:y.id,section_id:sec.id,code:'INF1',name:'Première infirmière',level:'1',monthly_fee:'55000',capacity:'50'};
 assert.equal((await post('promotion-create',promo,b.cookie)).status,404);
 assert.equal((await post('promotion-create',promo,a.cookie)).status,200);
 const {rows:[p]}=await db.query('SELECT id FROM promotions WHERE institution_id=$1',[a.id]);
 assert.equal((await post('fee-create',{promotion_id:p.id,kind:'Examen',label:'Examen test',amount:'10000',due_date:'2027-05-20'},a.cookie)).status,200);
 assert.equal((await post('fee-create',{promotion_id:p.id,kind:'Examen',label:'Examen test',amount:'10000',due_date:'2027-05-20'},b.cookie)).status,404);
 const yrB=await post('year-create',year,b.cookie);assert.equal(yrB.status,200);
 const {rows:[yb]}=await db.query('SELECT id FROM academic_years WHERE institution_id=$1',[b.id]);
 assert.equal((await post('year-current',{id:yb.id},b.cookie)).status,200);
 assert.equal((await post('promotion-create',{...promo,year_id:yb.id,section_id:'',code:'INF2'},b.cookie)).status,200);
 const {rows:[pb]}=await db.query('SELECT id FROM promotions WHERE institution_id=$1',[b.id]);
 const ident={nom:'AONLY-TEST',postnom:'SYNTHETIQUE',prenom:'A',gender:'F',birth_date:'2005-01-01',birth_place:'Test',guardian_phone:'0812345678',enrolled_on:'2026-01-01',promotion_id:p.id};
 assert.equal((await post('learner',ident,a.cookie,'https://other.example.test')).status,403);
 assert.equal((await post('learner',ident,b.cookie)).status,404);
 assert.equal((await post('learner',{...ident,guardian_phone:'123'},a.cookie)).status,400);
 assert.equal((await post('learner',ident,a.cookie)).status,200);
 assert.equal((await post('learner',ident,a.cookie)).status,409);
 assert.equal((await post('learner',{...ident,nom:'BONLY-TEST',prenom:'B',promotion_id:pb.id},b.cookie)).status,200);
 const {rows:[la]}=await db.query('SELECT id,matricule,version FROM learners WHERE institution_id=$1',[a.id]);assert.equal(la.matricule,'INF101');
 assert.equal((await post('learner-update',{...ident,id:la.id,version:String(la.version)},b.cookie)).status,404);
 assert.equal((await post('learner-update',{...ident,id:la.id,version:String(la.version),guardian_name:'Parent fictif'},a.cookie)).status,200);
 assert.equal((await post('learner-update',{...ident,id:la.id,version:String(la.version)},a.cookie)).status,409);
 assert.equal((await fetch(origin+'/apprenants/'+la.id,{headers:{cookie:b.cookie}})).status,404);
 assert.equal((await fetch(origin+'/apprenants/'+la.id,{headers:{cookie:a.cookie}})).status,200);
 for(const [i,own,other] of [[a,'AONLY-TEST','BONLY-TEST'],[b,'BONLY-TEST','AONLY-TEST']]){
  const page=await fetch(origin,{headers:{cookie:i.cookie}});assert.equal(page.status,200);const html=await page.text();assert.ok(html.includes(own));assert.ok(!html.includes(other));
 }
 const {rows:[en]}=await db.query('SELECT id FROM enrollments WHERE institution_id=$1 AND learner_id=$2',[a.id,la.id]);
 assert.equal((await post('anonymous-assign',{enrollment_id:en.id,mode:'generate'},b.cookie)).status,404);
 assert.equal((await post('anonymous-assign',{enrollment_id:en.id,mode:'generate'},a.cookie)).status,200);
 const {rows:[anon]}=await db.query('SELECT anonymous_code FROM enrollments WHERE id=$1',[en.id]);assert.match(anon.anonymous_code,/^[A-HJ-NP-Z][0-9]{2}[A-HJ-NP-Z][0-9][A-HJ-NP-Z]$/);
 assert.equal((await post('anonymous-assign',{enrollment_id:en.id,mode:'generate'},a.cookie)).status,409);
 const search=await post('learner-search',{q:'AONLY-TEST'},a.cookie);assert.equal(search.status,200);assert.equal(search.body.items.length,1);
 assert.equal((await post('learner-search',{q:'AONLY-TEST'},b.cookie)).body.items.length,0);
 assert.equal((await post('learner-search',{q:anon.anonymous_code},a.cookie)).body.items.length,1);
 assert.equal((await post('learner-reenroll',{id:la.id,promotion_id:p.id,enrolled_on:'2026-01-01'},a.cookie)).status,409);
 const invitation=await post('invite',{email:'teacher@example.test',role:'teacher'},a.cookie);assert.equal(invitation.status,200);
 assert.equal((await post('activate',{code:invitation.body.code,name:'Teacher test',password})).status,200);
 const teacher=await post('login',{slug:a.slug,email:'teacher@example.test',password});assert.equal(teacher.status,200);
 assert.equal((await post('invite',{email:'x@example.test',role:'admin'},teacher.cookie)).status,403);
 assert.equal((await post('year-create',year,teacher.cookie)).status,403);
 assert.equal((await post('learner-search',{q:'AONLY-TEST'},teacher.cookie)).status,403);
 assert.equal((await post('learner',{nom:'DENIED',postnom:'TEST',prenom:'X'},teacher.cookie)).status,403);
 const {rows:[teacherAccount]}=await db.query('SELECT id FROM accounts WHERE institution_id=$1 AND email=$2',[a.id,'teacher@example.test']);
 const {rows:[adminAccount]}=await db.query('SELECT id FROM accounts WHERE institution_id=$1 AND role=$2',[a.id,'admin']);
 assert.equal((await post('account-status',{id:teacherAccount.id,status:'suspended'},teacher.cookie)).status,403);
 assert.equal((await post('account-status',{id:teacherAccount.id,status:'suspended'},b.cookie)).status,404);
 assert.equal((await post('account-status',{id:adminAccount.id,status:'suspended'},a.cookie)).status,404);
 assert.equal((await post('account-status',{id:teacherAccount.id,status:'suspended'},a.cookie)).status,200);
 assert.equal((await post('learner',{nom:'DENIED',postnom:'TEST',prenom:'X'},teacher.cookie)).status,401);
 assert.equal((await post('login',{slug:a.slug,email:'teacher@example.test',password})).status,401);
 assert.equal((await post('account-status',{id:teacherAccount.id,status:'active'},a.cookie)).status,200);
 assert.equal((await post('login',{slug:a.slug,email:'teacher@example.test',password})).status,200);
 assert.equal((await post('logout',{},a.cookie)).status,200);
 assert.equal((await post('invite',{email:'x@example.test',role:'admin'},a.cookie)).status,401);
 const counts=await db.query('SELECT institution_id,count(*)::int AS count FROM learners GROUP BY institution_id');assert.equal(counts.rows.length,2);assert.ok(counts.rows.every(r=>r.count===1));
 const manifest=await fetch(origin+'/manifest.webmanifest');assert.equal(manifest.status,200);assert.equal((await manifest.json()).display,'standalone');
 console.log('Integration checks passed: activation, replay, sessions, RBAC, tenant isolation, CSRF, PWA manifest.');
}finally{await db.end();}
