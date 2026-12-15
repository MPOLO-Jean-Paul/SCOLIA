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
 const {rows:dues}=await db.query("SELECT fee_kind,fee_id,due_date FROM enrollment_fee_lines WHERE institution_id=$1 AND enrollment_id=$2 AND fee_kind='Mensualite' ORDER BY due_date",[a.id,en.id]);assert.equal(dues.length,10);
 const request={enrollment_id:en.id,idempotency_key:'10000000-0000-4000-8000-000000000001',items:dues.slice(0,2).map(x=>x.fee_kind+':'+x.fee_id),amount:'60000',date:'2026-12-01',method:'Especes'};
 assert.equal((await post('payment-collect',request,b.cookie)).status,404);
 const payment=await post('payment-collect',request,a.cookie);assert.equal(payment.status,200);
 assert.equal((await post('payment-collect',request,a.cookie)).body.receipt,payment.body.receipt);
 assert.equal((await post('payment-collect',{...request,amount:'61000'},a.cookie)).status,409);
 const {rows:alloc}=await db.query('SELECT amount::text FROM receipt_allocations WHERE institution_id=$1 AND receipt_id=$2 ORDER BY amount DESC',[a.id,payment.body.receipt]);assert.deepEqual(alloc.map(x=>x.amount),['55000.00','5000.00']);
 assert.equal((await post('payment-collect',{...request,idempotency_key:'10000000-0000-4000-8000-000000000002',amount:'100000'},a.cookie)).status,409);
 assert.equal((await fetch(origin+'/finance/recus/'+payment.body.receipt,{headers:{cookie:b.cookie}})).status,404);
 assert.equal((await fetch(origin+'/finance/recus/'+payment.body.receipt,{headers:{cookie:a.cookie}})).status,200);
 const report=await fetch(origin+'/finance/suivi?month='+dues[0].fee_id,{headers:{cookie:a.cookie}});assert.equal(report.status,200);assert.ok((await report.text()).includes('AONLY-TEST'));
 assert.equal((await post('payment-cancel',{receipt_id:payment.body.receipt,reason:'Erreur test'},b.cookie)).status,404);
 assert.equal((await post('payment-cancel',{receipt_id:payment.body.receipt,reason:'x'},a.cookie)).status,400);
 assert.equal((await post('payment-cancel',{receipt_id:payment.body.receipt,reason:'Erreur test'},a.cookie)).status,200);
 assert.equal((await post('payment-cancel',{receipt_id:payment.body.receipt,reason:'Erreur test'},a.cookie)).status,409);
 assert.equal((await post('payment-collect',request,a.cookie)).status,409);
 const {rows:[cancelled]}=await db.query('SELECT status,cancellation_reason FROM receipts WHERE id=$1',[payment.body.receipt]);assert.equal(cancelled.status,'Annule');assert.equal(cancelled.cancellation_reason,'Erreur test');
 const {rows:[restored]}=await db.query('SELECT paid::text,remaining::text FROM enrollment_fee_lines WHERE institution_id=$1 AND enrollment_id=$2 AND fee_id=$3',[a.id,en.id,dues[0].fee_id]);assert.equal(restored.paid,'0.00');assert.equal(restored.remaining,'55000.00');
 const cashPayment=await post('payment-collect',{...request,idempotency_key:'10000000-0000-4000-8000-000000000010'},a.cookie);assert.equal(cashPayment.status,200);
 const exp={date:'2026-12-01',amount:'10000',category:'Fournitures',beneficiary:'Fournisseur fictif',description:'Test',method:'Especes',idempotency_key:'10000000-0000-4000-8000-000000000011'};
 assert.equal((await post('expense-create',{...exp,amount:'70000'},a.cookie)).status,409);
 assert.equal((await post('expense-create',exp,a.cookie)).status,200);
 assert.equal((await post('expense-create',exp,a.cookie)).status,200);
 const {rows:[expense]}=await db.query('SELECT id,number FROM expenses WHERE institution_id=$1',[a.id]);assert.equal(expense.number,'DP-2026-000001');
 assert.equal((await post('expense-cancel',{id:expense.id,reason:'Erreur test'},b.cookie)).status,404);
 assert.equal((await post('cash-close',{date:'2026-12-01',amount:'49000'},a.cookie)).status,400);
 assert.equal((await post('cash-close',{date:'2026-12-01',amount:'50000'},a.cookie)).status,200);
 assert.equal((await post('cash-close',{date:'2026-12-01',amount:'50000'},a.cookie)).status,409);
 assert.equal((await post('expense-cancel',{id:expense.id,reason:'Erreur test'},a.cookie)).status,409);
 assert.equal((await post('payment-cancel',{receipt_id:cashPayment.body.receipt,reason:'Erreur test'},a.cookie)).status,409);
 assert.equal((await post('expense-create',{...exp,date:'2026-11-30',idempotency_key:'10000000-0000-4000-8000-000000000012'},a.cookie)).status,409);
 const {rows:[closing]}=await db.query('SELECT expected::text,counted::text,difference::text FROM cash_closings WHERE institution_id=$1',[a.id]);assert.deepEqual(closing,{expected:'50000.00',counted:'50000.00',difference:'0.00'});
 const cashPage=await fetch(origin+'/finance/caisse',{headers:{cookie:a.cookie}});assert.equal(cashPage.status,200);assert.ok((await cashPage.text()).includes('50000.00'));
 const coverage={enrollment_id:en.id,mode:'PartielleMensuelle',sponsor_name:'Garant fictif',reason:'Bourse test',effective_from:'2026-12-01',lines:[{period_id:dues[1].fee_id,amount:'10000'}]};
 assert.equal((await post('sponsorship-create',coverage,b.cookie)).status,404);
 assert.equal((await post('sponsorship-create',{...coverage,lines:[{period_id:dues[0].fee_id,amount:'1'}]},a.cookie)).status,409);
 assert.equal((await post('sponsorship-create',coverage,a.cookie)).status,200);
 const {rows:[covered]}=await db.query('SELECT paid::text,covered::text,remaining::text FROM enrollment_fee_lines WHERE institution_id=$1 AND enrollment_id=$2 AND fee_id=$3',[a.id,en.id,dues[1].fee_id]);assert.deepEqual(covered,{paid:'5000.00',covered:'10000.00',remaining:'40000.00'});
 assert.equal((await post('sponsorship-create',{...coverage,mode:'Complete',lines:[]},a.cookie)).status,409);
 const {rows:[sp]}=await db.query('SELECT id FROM sponsorships WHERE institution_id=$1',[a.id]);
 assert.equal((await post('sponsorship-end',{id:sp.id,reason:'Fin test'},b.cookie)).status,404);
 assert.equal((await post('sponsorship-end',{id:sp.id,reason:'Fin test'},a.cookie)).status,200);
 assert.equal((await post('sponsorship-create',{...coverage,mode:'Complete',lines:[]},a.cookie)).status,200);
 const {rows:[full]}=await db.query('SELECT sum(paid)::text AS paid,sum(remaining)::text AS remaining,sum(covered)::text AS covered FROM enrollment_fee_lines WHERE institution_id=$1 AND enrollment_id=$2',[a.id,en.id]);assert.deepEqual(full,{paid:'60000.00',remaining:'0.00',covered:'500000.00'});
 assert.equal((await fetch(origin+'/finance/prises-en-charge?enrollment='+en.id,{headers:{cookie:a.cookie}})).status,200);
 assert.equal((await fetch(origin+'/finance/prises-en-charge?enrollment='+en.id,{headers:{cookie:b.cookie}})).status,404);
 const invitation=await post('invite',{email:'teacher@example.test',role:'teacher'},a.cookie);assert.equal(invitation.status,200);
 assert.equal((await post('activate',{code:invitation.body.code,name:'Teacher test',password})).status,200);
 const teacher=await post('login',{slug:a.slug,email:'teacher@example.test',password});assert.equal(teacher.status,200);
 assert.equal((await post('invite',{email:'x@example.test',role:'admin'},teacher.cookie)).status,403);
 assert.equal((await post('year-create',year,teacher.cookie)).status,403);
 const staff={nom:'ENSEIGNANT-TEST',postnom:'FICTIF',prenom:'A',gender:'F',function:'Enseignant',hire_date:'2026-09-01'};
 assert.equal((await post('staff-create',staff,teacher.cookie)).status,403);
 assert.equal((await post('staff-create',staff,a.cookie)).status,200);
 const {rows:[st]}=await db.query('SELECT id FROM staff_members WHERE institution_id=$1',[a.id]);
 const {rows:[ta]}=await db.query("SELECT id FROM accounts WHERE institution_id=$1 AND email='teacher@example.test'",[a.id]);
 assert.equal((await post('staff-link',{staff_id:st.id,account_id:ta.id},b.cookie)).status,404);
 assert.equal((await post('staff-link',{staff_id:st.id,account_id:ta.id},a.cookie)).status,200);
 assert.equal((await post('period-create',{code:'S1',name:'Semestre 1',start_date:'2026-09-01',end_date:'2027-01-31'},a.cookie)).status,200);
 assert.equal((await post('period-create',{code:'S2',name:'Semestre 2',start_date:'2027-01-01',end_date:'2027-06-30'},a.cookie)).status,409);
 const course={promotion_id:p.id,number:'1',name:'Epidemiologie TEST',semester:'S1',hours:'30',coefficient:'2',max_score:'20'};
 assert.equal((await post('course-create',course,b.cookie)).status,404);
 assert.equal((await post('course-create',{...course,max_score:'2001'},a.cookie)).status,400);
 assert.equal((await post('course-create',course,a.cookie)).status,200);
 assert.equal((await post('course-create',course,a.cookie)).status,409);
 const {rows:[co]}=await db.query('SELECT id FROM courses WHERE institution_id=$1',[a.id]);
 assert.equal((await post('course-assign',{course_id:co.id,staff_id:st.id},teacher.cookie)).status,403);
 assert.equal((await post('course-assign',{course_id:co.id,staff_id:st.id},a.cookie)).status,200);
 assert.equal((await post('course-archive',{course_id:co.id,mode:'archive'},a.cookie)).status,409);
 const my=await fetch(origin+'/pedagogie',{headers:{cookie:teacher.cookie}});assert.equal(my.status,200);assert.ok((await my.text()).includes('Epidemiologie TEST'));
 const other=await fetch(origin+'/pedagogie',{headers:{cookie:b.cookie}});assert.equal(other.status,200);assert.ok(!(await other.text()).includes('Epidemiologie TEST'));
 const mark={course_id:co.id,kind:'S1',code:anon.anonymous_code,value:'10'};
 assert.equal((await post('mark-save',mark,b.cookie)).status,404);
 assert.equal((await post('mark-save',{...mark,kind:'S2'},teacher.cookie)).status,400);
 assert.equal((await post('mark-save',{...mark,value:'21'},teacher.cookie)).status,400);
 assert.equal((await post('mark-save',mark,teacher.cookie)).status,200);
 assert.equal((await post('mark-save',{...mark,value:'12'},teacher.cookie)).status,409);
 assert.equal((await post('mark-save',{...mark,kind:'Appui',value:'8'},teacher.cookie)).status,200);
 const sheet=await fetch(origin+'/pedagogie/cotes/'+co.id,{headers:{cookie:teacher.cookie}});assert.equal(sheet.status,200);const sheetHtml=await sheet.text();assert.ok(sheetHtml.includes(anon.anonymous_code));assert.ok(!sheetHtml.includes('AONLY-TEST'));
 assert.equal((await post('mark-submit',{course_id:co.id,kind:'S1'},teacher.cookie)).status,200);
 assert.equal((await post('mark-save',{...mark,value:'12'},a.cookie)).status,409);
 assert.equal((await post('mark-return',{course_id:co.id,kind:'S1',reason:'Correction test'},teacher.cookie)).status,403);
 assert.equal((await post('mark-return',{course_id:co.id,kind:'S1',reason:'Correction test'},a.cookie)).status,200);
 const result=await fetch(origin+'/pedagogie/resultats?promotion='+p.id+'&period=S1',{headers:{cookie:a.cookie}});assert.equal(result.status,200);const resultHtml=await result.text();assert.ok(resultHtml.includes('70.00'));assert.ok(resultHtml.includes('Admis'));
 assert.equal((await fetch(origin+'/pedagogie/resultats?promotion='+p.id,{headers:{cookie:teacher.cookie}})).status,404);
 assert.equal((await post('course-create',{...course,number:'2',name:'Anatomie TEST'},a.cookie)).status,200);
 const {rows:[co2]}=await db.query('SELECT id FROM courses WHERE institution_id=$1 AND number=2',[a.id]);
 assert.equal((await post('mark-save',{...mark,value:'20'},a.cookie)).status,200);
 const resultUrl=origin+'/pedagogie/resultats?promotion='+p.id+'&period=S1';
 const incompleteResult=await fetch(resultUrl,{headers:{cookie:a.cookie}});assert.equal(incompleteResult.status,200);assert.ok((await incompleteResult.text()).includes('Incomplet'));
 assert.equal((await post('mark-save',{...mark,course_id:co2.id,value:'8'},a.cookie)).status,200);
 const failedResult=await fetch(resultUrl,{headers:{cookie:a.cookie}});assert.equal(failedResult.status,200);const failedHtml=await failedResult.text();assert.ok(failedHtml.includes('70.00'));assert.ok(failedHtml.includes('Ajourné'));assert.ok(failedHtml.includes('Cours en échec'));
 assert.equal((await post('mark-save',{...mark,course_id:co2.id,value:'10'},a.cookie)).status,200);
 const passedResult=await fetch(resultUrl,{headers:{cookie:a.cookie}});assert.equal(passedResult.status,200);const passedHtml=await passedResult.text();assert.ok(passedHtml.includes('75.00'));assert.ok(passedHtml.includes('Admis'));
 const jury={promotion_id:p.id,period:'S1',enrollment_id:en.id,outcome:'Admis',reason:'Décision test'};
 assert.equal((await post('mark-save',{...mark,course_id:co2.id,value:'8'},a.cookie)).status,200);
 assert.equal((await post('jury-decision',jury,a.cookie)).status,409);
 assert.equal((await post('mark-save',{...mark,course_id:co2.id,value:'10'},a.cookie)).status,200);
 assert.equal((await post('jury-decision',jury,teacher.cookie)).status,403);
 assert.equal((await post('jury-decision',jury,a.cookie)).status,200);
 const close={promotion_id:p.id,period:'S1',president:'Jury fictif',password};
 assert.equal((await post('deliberation-close',{...close,password:'incorrect'},a.cookie)).status,403);
 assert.equal((await post('deliberation-close',close,a.cookie)).status,200);
 assert.equal((await post('mark-save',{...mark,value:'19'},a.cookie)).status,409);
 assert.equal((await post('course-create',{...course,number:'3',name:'Cours bloque'},a.cookie)).status,409);
 const lockedResult=await fetch(resultUrl,{headers:{cookie:a.cookie}});assert.equal(lockedResult.status,200);assert.ok((await lockedResult.text()).includes('officiels'));
 assert.equal((await post('deliberation-reopen',{...close,reason:'Correction fictive'},teacher.cookie)).status,403);
 assert.equal((await post('deliberation-reopen',{...close,reason:'Correction fictive'},a.cookie)).status,200);
 const {rows:[snap]}=await db.query('SELECT revision,reopen_reason FROM deliberation_snapshots WHERE institution_id=$1',[a.id]);assert.equal(snap.revision,1);assert.equal(snap.reopen_reason,'Correction fictive');
 assert.equal((await post('course-unassign',{course_id:co.id,reason:'Fin test'},a.cookie)).status,200);
 const removed=await fetch(origin+'/pedagogie',{headers:{cookie:teacher.cookie}});assert.equal(removed.status,200);assert.ok(!(await removed.text()).includes('Epidemiologie TEST'));
 assert.equal((await post('course-archive',{course_id:co.id,mode:'archive'},a.cookie)).status,200);
 assert.equal((await post('course-archive',{course_id:co.id,mode:'restore'},a.cookie)).status,200);
 assert.equal((await post('jury-standard',{promotion_id:p.id},teacher.cookie)).status,403);
 assert.equal((await post('jury-standard',{promotion_id:p.id},b.cookie)).status,404);
 assert.equal((await post('jury-standard',{promotion_id:p.id},a.cookie)).status,200);
 assert.equal((await post('jury-standard',{promotion_id:p.id},a.cookie)).status,200);
 const {rows:exams}=await db.query("SELECT id,name,semester,max_score::text FROM courses WHERE institution_id=$1 AND semester IN ('JuryEpreuve','JuryBloc') ORDER BY number",[a.id]);assert.equal(exams.length,7);assert.equal(exams.reduce((n,e)=>n+Number(e.max_score),0),675);
 assert.equal((await post('course-assign',{course_id:exams[0].id,staff_id:st.id},a.cookie)).status,409);
 const examMark={course_id:exams[0].id,kind:'Jury',code:anon.anonymous_code,value:'150'};
 assert.equal((await post('mark-save',examMark,teacher.cookie)).status,404);
 assert.equal((await post('mark-save',{...examMark,kind:'Appui',value:'10'},a.cookie)).status,400);
 assert.equal((await post('mark-save',{...examMark,value:'151'},a.cookie)).status,400);
 for(const e of exams)assert.equal((await post('mark-save',{...examMark,course_id:e.id,value:e.max_score},a.cookie)).status,200);
 const semesterResult=await fetch(resultUrl,{headers:{cookie:a.cookie}});assert.equal(semesterResult.status,200);assert.ok((await semesterResult.text()).includes('75.00'));
 const annualUrl=origin+'/pedagogie/resultats?promotion='+p.id+'&period=Annuel';
 const annualResult=await fetch(annualUrl,{headers:{cookie:a.cookie}});assert.equal(annualResult.status,200);const annualHtml=await annualResult.text();assert.ok(annualHtml.includes('515.00'));assert.ok(annualHtml.includes('160.00'));
 const annualClose={...close,period:'Annuel'};
 assert.equal((await post('deliberation-close',annualClose,a.cookie)).status,200);
 assert.equal((await post('mark-save',{...examMark,value:'140'},a.cookie)).status,409);
 assert.equal((await post('jury-standard',{promotion_id:p.id},a.cookie)).status,409);
 const {rows:[annualSnap]}=await db.query("SELECT s.results FROM deliberation_snapshots s JOIN deliberation_sessions d ON d.institution_id=s.institution_id AND d.id=s.session_id WHERE d.institution_id=$1 AND d.period='Annuel'",[a.id]);
 assert.equal(Number(annualSnap.results[0].max),715);assert.equal(Number(annualSnap.results[0].points),705);assert.equal(annualSnap.results[0].final,'Admis');
 assert.equal((await post('learner-search',{q:'AONLY-TEST'},teacher.cookie)).status,403);
 assert.equal((await post('payment-collect',request,teacher.cookie)).status,403);
 assert.equal((await post('expense-create',exp,teacher.cookie)).status,403);
 assert.equal((await post('sponsorship-create',coverage,teacher.cookie)).status,403);
 assert.equal((await post('cash-close',{date:'2026-12-01',amount:'0'},teacher.cookie)).status,403);
 assert.equal((await post('payment-cancel',{receipt_id:payment.body.receipt,reason:'Erreur test'},teacher.cookie)).status,403);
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
 const thresholdChecks=await db.query(`SELECT scolia_promotion_threshold_met('ITM',59.99,NULL,NULL,true) AS itm_fail,
 scolia_promotion_threshold_met('ITM',60,NULL,NULL,true) AS itm_pass,
 scolia_promotion_threshold_met('IEM',60,NULL,NULL,true) AS iem_pass,
 scolia_promotion_threshold_met('EPST',49.99,NULL,NULL,true) AS epst_fail,
 scolia_promotion_threshold_met('EPST',50,NULL,NULL,true) AS epst_pass,
 scolia_promotion_threshold_met('ESU',99,44,60,true) AS esu_fail,
 scolia_promotion_threshold_met('ESU',20,45,60,true) AS esu_pass,
 scolia_promotion_threshold_met('ESU',100,60,60,true) AS esu_all,
 scolia_promotion_threshold_met('ESU',75,NULL,60,true) AS esu_unknown,
 scolia_promotion_threshold_met('ESU',75,45,30,true) AS esu_invalid,
 scolia_promotion_threshold_met('ITM',90,NULL,NULL,false) AS incomplete`);
 assert.deepEqual(thresholdChecks.rows[0],{itm_fail:false,itm_pass:true,iem_pass:true,epst_fail:false,epst_pass:true,esu_fail:false,esu_pass:true,esu_all:true,esu_unknown:null,esu_invalid:null,incomplete:null});
 const eligible=await db.query(`SELECT scolia_promotion_eligible('ITM',85,NULL,NULL,true,1) AS high_failed,
 scolia_promotion_eligible('ITM',60,NULL,NULL,true,0) AS itm_pass,
 scolia_promotion_eligible('ITM',59.99,NULL,NULL,true,0) AS itm_low,
 scolia_promotion_eligible('IEM',90,NULL,NULL,true,2) AS iem_failed,
 scolia_promotion_eligible('ITM',80,NULL,NULL,true,NULL) AS unknown,
 scolia_promotion_eligible('ITM',80,NULL,NULL,false,0) AS incomplete,
 scolia_promotion_eligible('EPST',50,NULL,NULL,true,NULL) AS epst_pass,
 scolia_promotion_eligible('ESU',NULL,45,60,true,NULL) AS esu_pass`);
 assert.deepEqual(eligible.rows[0],{high_failed:false,itm_pass:true,itm_low:false,iem_failed:false,unknown:null,incomplete:null,epst_pass:true,esu_pass:true});
 // Separate fictitious EPST tenant after existing learner-count checks.
 const eSchool=await seed('epst-fixture','epst@example.test');await db.query("UPDATE institutions SET kind='EPST' WHERE id=$1",[eSchool.id]);
 assert.equal((await post('activate',{code:eSchool.code,name:'EPST test',password})).status,200);
 const el=await post('login',{slug:eSchool.slug,email:eSchool.email,password});assert.equal(el.status,200);
 assert.equal((await post('year-create',year,el.cookie)).status,200);
 const {rows:[ey]}=await db.query('SELECT id FROM academic_years WHERE institution_id=$1',[eSchool.id]);
 assert.equal((await post('year-current',{id:ey.id},el.cookie)).status,200);
 assert.equal((await post('promotion-create',{...promo,year_id:ey.id,section_id:'',code:'PR01'},el.cookie)).status,200);
 const {rows:[ep]}=await db.query('SELECT id FROM promotions WHERE institution_id=$1',[eSchool.id]);
 const config={promotion_id:ep.id,cycle:'Primaire',work_periods:'2',exam_factor:'2',confirm:'yes'};
 assert.equal((await post('epst-configure',config,b.cookie)).status,404);
 assert.equal((await post('epst-configure',config,el.cookie)).status,200);
 assert.equal((await post('epst-configure',config,el.cookie)).status,409);
 assert.equal((await post('learner',{...ident,nom:'EPST-TEST',promotion_id:ep.id},el.cookie)).status,200);
 const {rows:[ee]}=await db.query('SELECT id FROM enrollments WHERE institution_id=$1',[eSchool.id]);
 assert.equal((await post('epst-subject',{promotion_id:ep.id,code:'MATH',name:'Mathématiques',period_max:'20'},el.cookie)).status,200);
 const {rows:[es]}=await db.query('SELECT id FROM epst_subjects WHERE institution_id=$1',[eSchool.id]);
 const {rows:ed}=await db.query('SELECT id FROM epst_periods WHERE institution_id=$1 ORDER BY ordinal',[eSchool.id]);assert.equal(ed.length,9);
 const ec={promotion_id:ep.id,enrollment_id:ee.id,subject_id:es.id,period_id:ed[0].id,evaluation_code:'DEV1',score:'5',max_score:'10'};
 assert.equal((await post('epst-score',{...ec,score:'11'},el.cookie)).status,400);
 assert.equal((await post('epst-score',ec,b.cookie)).status,404);
 assert.equal((await post('epst-score',ec,el.cookie)).status,200);
 assert.equal((await post('epst-score',ec,el.cookie)).status,409);
 const eu=origin+'/pedagogie/epst?promotion='+ep.id;
 const partial=await fetch(eu,{headers:{cookie:el.cookie}});assert.equal(partial.status,200);assert.ok((await partial.text()).includes('Incomplet'));
 for(const d of ed.slice(1))assert.equal((await post('epst-score',{...ec,period_id:d.id},el.cookie)).status,200);
 const done=await fetch(eu,{headers:{cookie:el.cookie}});assert.equal(done.status,200);const eh=await done.text();assert.ok(eh.includes('50.00'));assert.ok(eh.includes('Seuil atteint'));
 assert.equal((await fetch(eu,{headers:{cookie:b.cookie}})).status,404);
 const epClose={promotion_id:ep.id,max_repechage:'2',confirm:'yes',password};
 assert.equal((await post('epst-subject',{promotion_id:ep.id,code:'FR',name:'Français',period_max:'20'},el.cookie)).status,200);
 const {rows:[fr]}=await db.query("SELECT id FROM epst_subjects WHERE institution_id=$1 AND code='FR'",[eSchool.id]);
 assert.equal((await post('epst-close-first',epClose,el.cookie)).status,409);
 for(const d of ed){
  assert.equal((await post('epst-score',{...ec,period_id:d.id,score:'8',confirm_replace:'yes'},el.cookie)).status,200);
  assert.equal((await post('epst-score',{...ec,subject_id:fr.id,period_id:d.id,score:'2'},el.cookie)).status,200);
 }
 assert.equal((await post('epst-close-first',{...epClose,password:'incorrect'},el.cookie)).status,403);
 assert.equal((await post('epst-close-first',epClose,b.cookie)).status,404);
 assert.equal((await post('epst-close-first',epClose,el.cookie)).status,200);
 const {rows:[epSession]}=await db.query('SELECT status,first_results FROM epst_sessions WHERE institution_id=$1',[eSchool.id]);assert.equal(epSession.status,'Repechage');assert.equal(epSession.first_results[0].decision,'Repêchage');
 assert.equal((await post('epst-score',{...ec,score:'10',confirm_replace:'yes'},el.cookie)).status,409);
 assert.equal((await post('epst-close-final',epClose,el.cookie)).status,409);
 const retryMark={promotion_id:ep.id,enrollment_id:ee.id,subject_id:fr.id,score:'5',max_score:'10'};
 assert.equal((await post('epst-repechage',{...retryMark,subject_id:es.id},el.cookie)).status,404);
 assert.equal((await post('epst-repechage',retryMark,el.cookie)).status,200);
 assert.equal((await post('epst-close-final',epClose,el.cookie)).status,200);
 const {rows:[finalEp]}=await db.query('SELECT status,final_results FROM epst_sessions WHERE institution_id=$1',[eSchool.id]);assert.equal(finalEp.status,'Cloturee');assert.equal(finalEp.final_results[0].decision,'Passe après repêchage');
 assert.equal((await post('epst-repechage',retryMark,el.cookie)).status,409);
 console.log('Integration checks passed: activation, replay, sessions, RBAC, tenant isolation, CSRF, PWA manifest.');
}finally{await db.end();}
