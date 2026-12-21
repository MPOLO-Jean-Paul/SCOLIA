// Recette d’import HTTP dans le PostgreSQL jetable du workflow.
import assert from 'node:assert/strict';
import {createHash, randomUUID, scryptSync} from 'node:crypto';
import ExcelJS from 'exceljs';
import pg from 'pg';
import {balanceHeader,registryContentType,registryHeaders,registryVersion} from '../lib/registry-workbook-schema.ts';

if (process.env.SCOLIA_TEST_DATABASE!=='disposable' || !process.env.DATABASE_URL)
  throw new Error('Base PostgreSQL jetable requise.');
const origin = process.env.TEST_ORIGIN || 'http://localhost:3000';
const client = new pg.Client({connectionString:process.env.DATABASE_URL});
const today = new Intl.DateTimeFormat('sv-SE',{timeZone:'Africa/Lubumbashi',year:'numeric',month:'2-digit',day:'2-digit'}).format(new Date());
const yesterday = new Date(Date.parse(today)-86_400_000).toISOString().slice(0,10);
const year = String(Math.min(Number(today.slice(0,4)),2026))+'-'+String(Math.min(Number(today.slice(0,4)),2026)+1);
const first = year.slice(0,4);
const receiptId = randomUUID();
const secondReceiptId = randomUUID();
const verification1 = randomUUID().replace(/-/g,'').slice(0,12).toUpperCase();
const verification2 = randomUUID().replace(/-/g,'').slice(0,12).toUpperCase();

async function session(institution,role) {
  const {rows:[account]} = await client.query(`
    INSERT INTO accounts(institution_id,email,name,role,password_hash) VALUES($1,$2,$2,$3,'fixture-test') RETURNING id`,
    [institution,randomUUID()+'@example.invalid',role]);
  const token = randomUUID();
  const hash = createHash('sha256').update(token).digest('hex');
  await client.query("INSERT INTO sessions(token_hash,institution_id,account_id,expires_at) VALUES($1,$2,$3,now()+interval '15 minutes')",
    [hash,institution,account.id]);
  return {id:account.id,cookie:'__Host-scolia_session='+token+'; scolia_session='+token};
}

async function target(state='active') {
  const {rows:[school]} = await client.query("INSERT INTO institutions(slug,name,kind,access_state) VALUES($1,'École fictive','ITM','active') RETURNING id",
    ['registre-'+randomUUID()]);
  const admin = await session(school.id,'admin');
  const secretary = await session(school.id,'secretary');
  const {rows:[annual]} = await client.query(`
    INSERT INTO academic_years(institution_id,label,start_date,end_date,month_count,due_day,is_current)
    VALUES($1,$2,$3,$4,2,15,true) RETURNING id`,[school.id,year,first+'-09-01',first+'-10-31']);
  await client.query(`
    INSERT INTO billing_periods(institution_id,year_id,month_start,due_date)
    VALUES($1,$2,$3,$4),($1,$2,$5,$6)`,[school.id,annual.id,first+'-09-01',first+'-10-15',first+'-10-01',first+'-11-15']);
  if (state!=='active') await client.query('UPDATE institutions SET access_state=$2 WHERE id=$1',[school.id,state]);
  return {id:school.id,admin,secretary};
}

async function workbook(invalid=false) {
  const excel = new ExcelJS.Workbook();
  const notice = excel.addWorksheet('NOTICE');
  notice.getCell('A1').value = registryVersion;
  notice.getCell('B2').value = year;
  notice.getCell('B7').value = 'CDF';
  for (const [name,headers] of Object.entries(registryHeaders)) {
    const sheet = excel.addWorksheet(name);
    sheet.getRow(4).values = name==='PAIEMENTS' ? [...headers,balanceHeader] : headers;
  }
  excel.getWorksheet('PROMOTIONS').addRow(['IMP1','Classe de recette','Section fictive','1',year,'','','Active']);
  excel.getWorksheet('APPRENANTS').addRow(['000351','Fictif','Import','Élise','F',String(Number(first)-17)+'-05-01','Test','IMP1','Parent',
    '0812345678','',first+'-09-02',year,'Actif','Adresse','Congolaise','000084','0812345679','fixture@example.invalid','Parent',
    'Notes de test','','','Non']);
  excel.getWorksheet('CATEGORIES').addRow(['Examen','20','','Oui','1']);
  excel.getWorksheet('FRAIS').addRows([
    ['sept','IMP1','Mensualite',first+'-09','','Septembre','50',first+'-10-15','1'],
    ['oct','IMP1','Mensualite',first+'-10','','Octobre','50',first+'-11-15','2'],
    ['exam','IMP1','Examen','','Examen','Examen','20',first+'-11-15','3'],
  ]);
  excel.getWorksheet('PAIEMENTS').addRows([
    [receiptId,'RC-'+first+'-000051',verification1,'000351',yesterday,'60','Banque','Virement fictif','Payeur fictif',
      '0812345678','Observation de recette','Caissier fictif','Valide','','','','60.00'],
    [secondReceiptId,'RC-'+first+'-000052',verification2,'000351',yesterday,'5','Especes','','','','','Caissier fictif',
      'Annule',new Date().toISOString(),'Annulation fictive','Motif de recette',''],
  ]);
  excel.getWorksheet('AFFECTATIONS').addRows([[receiptId,'sept','50'],[receiptId,'oct',invalid?'11':'10'],[secondReceiptId,'exam','5']]);
  return Buffer.from(await excel.xlsx.writeBuffer());
}

async function send(data, mode, cookie='', source=origin) {
  const response = await fetch(origin+'/api/registry-import?mode='+mode,{method:'POST',
    headers:{origin:source,'content-type':registryContentType,...(cookie?{cookie}:{})},body:data});
  assert.match(response.headers.get('cache-control')??'',/no-store/);
  return {status:response.status,data:await response.json()};
}

async function records(school) {
  const {rows:[stats]} = await client.query(`
    SELECT (SELECT count(*)::int FROM learners WHERE institution_id=$1) AS students,
      (SELECT count(*)::int FROM promotions WHERE institution_id=$1) AS promotions,
      (SELECT count(*)::int FROM receipts WHERE institution_id=$1) AS receipts,
      (SELECT count(*)::int FROM receipt_allocations WHERE institution_id=$1) AS allocations`,[school.id]);
  return stats;
}

await client.connect();
let previousInitialization;
try {
  const {rows:[state]} = await client.query('SELECT initialized_at FROM platform_state WHERE singleton');
  previousInitialization = state.initialized_at;
  await client.query('UPDATE platform_state SET initialized_at=coalesce(initialized_at,now()) WHERE singleton');
  const school = await target();
  const other = await target();
  const readOnly = await target('readonly');
  const closedCash = await target();
  await client.query(`INSERT INTO cash_closings(institution_id,closing_date,period_start,opening,cash_in,cash_out,expected,counted,difference,created_by)
    VALUES($1,$2,$2,0,0,0,0,0,0,$3)`,[closedCash.id,today,closedCash.admin.id]);
  // Exercise the same JSON login and session cookie as the native client.
  const password = randomUUID();
  const salt = randomUUID().replaceAll('-','');
  const hash = salt+':'+scryptSync(password,salt,64).toString('hex');
  const {rows:[account]} = await client.query(
    'UPDATE accounts a SET password_hash=$1 FROM institutions i WHERE a.id=$2 AND i.id=a.institution_id RETURNING a.email,i.slug',
    [hash,school.admin.id]);
  const post = (action,body,cookie='') => fetch(origin+'/api/'+action,{method:'POST',redirect:'manual',
    headers:{origin,'content-type':'application/json',...(cookie?{cookie}:{})},body:JSON.stringify(body)});
  const connect = () => post('login',{email:account.email.toUpperCase(),slug:account.slug.toUpperCase(),password});
  const login = await connect();
  assert.equal(login.status,200);
  const sessionCookie = login.headers.get('set-cookie')?.split(';')[0];
  assert.match(sessionCookie??'',/^__Host-scolia_session=.+/);
  const permissions = await post('pointage-context',{},sessionCookie);
  assert.equal(permissions.status,200);
  const rights = await permissions.json();
  assert.equal(rights.canReadRegistry,true);
  assert.equal(rights.canConfigure,true);
  assert.equal(rights.writable,true);
  assert.equal(rights.available,false);
  assert.equal(rights.name,'');
  assert.match(rights.today,/^\d{4}-\d{2}-\d{2}$/);
  school.admin.cookie = sessionCookie;
  const valid = await workbook();
  assert.equal((await send(valid,'preview')).status,401);
  assert.equal((await send(valid,'preview',school.admin.cookie,'https://fic.test')).status,403);
  assert.equal((await send(valid,'preview',school.secretary.cookie)).status,403);
  assert.equal((await send(valid,'apply',readOnly.admin.cookie)).status,423);
  const closed = await send(valid,'apply',closedCash.admin.cookie);
  assert.equal(closed.status,409,JSON.stringify(closed));
  assert.match(closed.data.error,/caisse/i);
  assert.deepEqual(await records(closedCash),{students:0,promotions:0,receipts:0,allocations:0});
  assert.equal((await send(valid,'unknown',school.admin.cookie)).status,400);

  const bad = await send(await workbook(true),'apply',school.admin.cookie);
  assert.equal(bad.status,400,JSON.stringify(bad));
  assert.deepEqual(await records(school),{students:0,promotions:0,receipts:0,allocations:0});
  const preview = await send(valid,'preview',school.admin.cookie);
  assert.equal(preview.status,200,JSON.stringify(preview));
  assert.deepEqual(preview.data,{applied:false,promotions:1,students:1,enrollments:1,fees:1,receipts:2,allocations:3,alreadyPresent:0});
  assert.deepEqual(await records(school),{students:0,promotions:0,receipts:0,allocations:0});

  const applied = await Promise.all([send(valid,'apply',school.admin.cookie),send(valid,'apply',school.admin.cookie)]);
  assert.ok(applied.every(r=>r.status===200),JSON.stringify(applied));
  assert.deepEqual(applied.map(r=>r.data.receipts).sort((a,b)=>a-b),[0,2]);
  assert.deepEqual(await records(school),{students:1,promotions:1,receipts:2,allocations:3});
  const directory = await post('learner-registry',{page:1},sessionCookie);
  assert.equal(directory.status,200);
  assert.equal((await directory.json()).total,1);
  const download = await post('registry-export',{version:2,q:'',promotion:null,month:null},sessionCookie);
  assert.equal(download.status,200);
  const bytes = Buffer.from(await download.arrayBuffer());
  const actual = new ExcelJS.Workbook();
  await actual.xlsx.load(bytes);
  const notice = actual.getWorksheet('NOTICE');
  for (const [index,name] of Object.keys(registryHeaders).entries()) {
    assert.equal(notice.getCell('A'+(11+index)).value,name);
    assert.equal(notice.getCell('B'+(11+index)).value,String(actual.getWorksheet(name).rowCount-4));
  }
  assert.equal(notice.getCell('B15').value,'2');
  assert.equal(notice.getCell('B16').value,'3');
  const replay = await send(bytes,'preview',sessionCookie);
  assert.equal(replay.status,200,JSON.stringify(replay));
  assert.equal(replay.data.receipts,0);
  assert.equal(replay.data.allocations,0);
  for (const name of ['PAIEMENTS','AFFECTATIONS']) {
    const sheet = actual.getWorksheet(name);
    sheet.eachRow(row => { if (row.getCell(1).value===secondReceiptId) row.values=[]; });
  }
  const truncated = await send(Buffer.from(await actual.xlsx.writeBuffer()),'apply',sessionCookie);
  assert.equal(truncated.status,400,JSON.stringify(truncated));
  assert.match(truncated.data.error,/PAIEMENTS/);
  assert.deepEqual(await records(school),{students:1,promotions:1,receipts:2,allocations:3});
  const {rows:[student]} = await client.query('SELECT matricule,gender,permanent_number,nationality FROM learners WHERE institution_id=$1',[school.id]);
  assert.deepEqual(student,{matricule:'000351',gender:'F',permanent_number:'000084',nationality:'Congolaise'});
  const {rows:[ledger]} = await client.query('SELECT sum(paid)::text AS paid,sum(remaining)::text AS remaining FROM enrollment_fee_lines WHERE institution_id=$1',[school.id]);
  assert.deepEqual(ledger,{paid:'60.00',remaining:'60.00'});
  const {rows:[numbering]} = await client.query('SELECT last_number FROM receipt_counters WHERE institution_id=$1',[school.id]);
  assert.equal(numbering.last_number,'52');
  const {rows:[cancelled]} = await client.query("SELECT status,snapshot->>'cancelled_by' AS actor FROM receipts WHERE institution_id=$1 AND id=$2",
    [school.id,secondReceiptId]);
  assert.deepEqual(cancelled,{status:'Annule',actor:'Annulation fictive'});
  assert.equal((await send(valid,'apply',other.admin.cookie)).status,409);
  assert.deepEqual(await records(other),{students:0,promotions:0,receipts:0,allocations:0});
  assert.equal((await post('logout',{},sessionCookie)).status,200);
  assert.equal((await post('learner-registry',{page:1},sessionCookie)).status,401);
  assert.equal((await post('pointage-context',{},sessionCookie)).status,401);
  const next = await connect();
  assert.equal(next.status,200);
  const nextCookie = next.headers.get('set-cookie')?.split(';')[0];
  assert.ok(nextCookie && nextCookie!==sessionCookie);
  await client.query("UPDATE sessions SET expires_at=now()-interval '1 second' WHERE account_id=$1",[school.admin.id]);
  assert.equal((await post('pointage-context',{},nextCookie)).status,401);
  await client.query("UPDATE institutions SET access_state='suspended' WHERE id=$1",[school.id]);
  const blocked = await connect();
  assert.equal(blocked.status,401);
  assert.equal(blocked.headers.get('set-cookie'),null);
  console.log('Authentification native validée : accès, déconnexion, reconnexion, expiration et suspension.');
  console.log('Classeur central : aperçu sans écriture, import atomique, réessai simultané, soldes exacts et isolation validés.');
} finally {
  if (previousInitialization!==undefined)
    await client.query('UPDATE platform_state SET initialized_at=$1 WHERE singleton',[previousInitialization]);
  await client.end();
}
