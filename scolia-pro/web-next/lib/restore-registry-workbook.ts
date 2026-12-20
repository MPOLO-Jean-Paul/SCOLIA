import {randomUUID,createHash} from 'node:crypto';
import type {PoolClient} from 'pg';
import type {Account} from './auth';
import {cashToday,cashLastClosing,cashDateLocked} from './cash';
import {tx} from './db';
import {periodLocked} from './deliberations';
import {money,readCents,RegistryImportError,type Workbook} from './read-registry-workbook';

type ValueOf<M> = M extends Map<string,infer V> ? V : never;
type Learner = ValueOf<Workbook['students']>;
type ExistingLearner = Pick<Learner,'matricule'|'nom'|'postnom'|'prenom'|'gender'|'birth_date'> & {
  id:string; enrollment_id:string|null; promotion_id:string|null;
};
type Promotion = {id:string;code:string;monthly_fee:string;capacity:number|null};
type CatalogFee = {id:string;promotion_id:string;kind:string;label:string;amount:string;due:string};
type Due = {id:string;code:string;kind:'Mensualite'|'Ponctuel';label:string};
type Receipt = ValueOf<Workbook['receipts']>;
type Portion = {id:string;kind:Due['kind'];label:string;amount:string};
type Enrollment = {id:string;learner_id:string;promotion_id:string};
type StoredReceipt = {
  id:string;enrollment_id:string;number:string;verification_code:string;date:string;amount:string;method:string;
  reference:string|null;status:string;cancelled_at:Date|null;cancellation_reason:string|null;cancelled_by:string|null;
  payer:string|null;payer_phone:string|null;cashier:string|null;note:string|null;balance_after:string|null;
  allocations:Portion[];
};

export type RegistryImportReport = {
  applied:boolean; promotions:number; students:number; enrollments:number; fees:number; receipts:number; allocations:number; alreadyPresent:number;
};
function conflict(message:string):never { throw new RegistryImportError(message,409); }
function dataError(message:string):never { throw new RegistryImportError(message); }
const identityKey = (text:string) => text.normalize('NFD').replace(/\p{Mn}/gu,'').trim().replace(/\s+/g,' ').toUpperCase();
const portionKey = (line:Pick<Portion,'kind'|'id'>) => line.kind+':'+line.id;
const dateAt = (value:string|null) => value === null ? null : new Date(value).toISOString();
const asJson = (rows: unknown) => JSON.stringify(rows);

export async function restoreRegistryWorkbook(book: Workbook, account: Account, sessionHash: string, apply: boolean): Promise<RegistryImportReport> {
  if (account.role !== 'admin') throw new RegistryImportError('L’import du registre est réservé à l’administrateur.',403);
  const scope = account.institution_id;
  try {
    return await tx(async c => {
      // Le verrou est aussi utilisé par la caisse, les inscriptions et le catalogue.
      const {rows:[school]} = await c.query<{name:string;currency_code:string;currency_symbol:string;whole_amounts_only:boolean;access_state:string}>(`
        SELECT name,currency_code,currency_symbol,whole_amounts_only,access_state FROM institutions WHERE id=$1 FOR UPDATE`,[scope]);
      const actor = await c.query(`
        SELECT a.id FROM accounts a JOIN sessions s ON (s.institution_id,s.account_id)=(a.institution_id,a.id)
        WHERE a.institution_id=$1 AND a.id=$2 AND s.token_hash=$3 AND s.expires_at>clock_timestamp()
          AND a.active AND a.role='admin' FOR SHARE OF a,s`,[scope,account.id,sessionHash]);
      if (!actor.rowCount) throw new RegistryImportError('La session centrale a expiré ou ses droits ont changé.',401);
      if (!school || school.access_state !== 'active')
        throw new RegistryImportError('Cet établissement est indisponible en écriture.',423);
      if (school.currency_code!==book.currency) conflict('La devise du classeur diffère de celle de l’établissement.');
      const {rows:[year]} = await c.query<{id:string;label:string}>(
        'SELECT id,label FROM academic_years WHERE institution_id=$1 AND is_current AND NOT closed FOR SHARE',[scope]);
      if (!year || year.label!==book.year) conflict('Le classeur doit correspondre à l’année scolaire courante ouverte.');

      const today = cashToday();
      const {promotions,fees,created:promotionCount,newFees} = await restoreCatalog(c, scope, year.id, book, school.whole_amounts_only);
      const {enrollments, studentCount, enrollmentCount} = await restoreLearners(c, scope, year.id, book, promotions, today);
      const finance = await restoreReceipts(c,scope,account.id,school,book,fees,enrollments,today);
      const report = {applied:apply,promotions:promotionCount,students:studentCount,enrollments:enrollmentCount,fees:newFees,...finance};
      if (apply && (report.promotions || report.students || report.enrollments || report.receipts || newFees))
        await c.query(`INSERT INTO audit_events(institution_id,actor_id,action,subject_id)
          VALUES($1,$2,'registry.import',$3)`,[scope,account.id,year.id]);
      return report;
    }, {rollbackOnly:!apply});
  } catch (error) {
    if ((error as {code?:string}).code === '23505')
      conflict('Un identifiant du classeur est déjà utilisé. Aucune donnée du classeur n’a été enregistrée.');
    throw error;
  }
}

async function restoreCatalog(c: PoolClient, scope:string, year:string, book:Workbook, whole:boolean) {
  const {rows: periods} = await c.query<{id:string;month:string;due:string}>(
    "SELECT id,to_char(month_start,'YYYY-MM') AS month,due_date::text AS due FROM billing_periods WHERE institution_id=$1 AND year_id=$2",[scope,year]);
  const periodByMonth = new Map(periods.map(p=>[p.month,p]));
  const feesByPromotion = new Map<string,ValueOf<Workbook['fees']>[]>();
  for (const fee of book.fees.values()) {
    if (!book.promotions.has(fee.code)) dataError('Un frais indique une promotion absente du classeur.');
    if (whole && fee.amount%100n) dataError('Cette devise exige des montants entiers.');
    const list = feesByPromotion.get(fee.code) ?? [];
    list.push(fee);
    feesByPromotion.set(fee.code,list);
  }
  const {rows: existing} = await c.query<Promotion>(
    'SELECT id,code,monthly_fee::text,capacity FROM promotions WHERE institution_id=$1 AND year_id=$2',[scope,year]);
  const promotions = new Map(existing.map(p=>[p.code,p]));
  const {rows: sections} = await c.query<{id:string;name:string}>(
    'SELECT id,name FROM sections WHERE institution_id=$1 ORDER BY code',[scope]);
  const sectionByName = new Map(sections.map(s=>[identityKey(s.name),s.id]));
  const newSections: {id:string;code:string;name:string}[] = [];
  const newPromotions: (Promotion & {name:string;level:number;active:boolean;section_id:string|null})[] = [];
  const mapped = new Map<string,Due>();
  const usedFees = new Set<string>();
  const {rows: oldFees} = await c.query<CatalogFee>(`
    SELECT f.id,f.promotion_id,f.kind,f.label,f.amount::text,f.due_date::text AS due FROM promotion_fees f
    JOIN promotions p ON (p.institution_id,p.id)=(f.institution_id,f.promotion_id)
    WHERE p.institution_id=$1 AND p.year_id=$2`,[scope,year]);
  const feeMatchKey = (p:string,k:string,l:string) => JSON.stringify([p,k,l]);
  const knownFees = new Map(oldFees.map(f=>[feeMatchKey(f.promotion_id,f.kind,f.label),f]));
  const newFees: CatalogFee[] = [];

  for (const row of book.promotions.values()) {
    const fees = feesByPromotion.get(row.code) ?? [];
    const monthly = fees.filter(f=>f.kind==='Mensualite');
    const tariff = monthly[0]?.amount ?? 0n;
    if (monthly.length>0 && (monthly.length!==periods.length || monthly.some(f=>f.amount!==tariff)))
      conflict(`La promotion ${row.code} doit avoir le même tarif pour chaque mois du calendrier central.`);
    let promotion = promotions.get(row.code);
    if (!promotion) {
      if (row.level<1) conflict(`Renseignez un niveau valide pour la promotion ${row.code}.`);
      let sectionId = row.section ? sectionByName.get(identityKey(row.section)) ?? null : null;
      if (row.section && !sectionId) {
        sectionId = randomUUID();
        newSections.push({id:sectionId,code:'X'+sectionId.replace(/-/g,'').slice(0,19).toUpperCase(),name:row.section});
        sectionByName.set(identityKey(row.section),sectionId);
      }
      const created = {id:randomUUID(),code:row.code,monthly_fee:money(tariff),capacity:null,name:row.name,
        level:row.level,active:row.active,section_id:sectionId};
      newPromotions.push(created);
      promotion = created;
      promotions.set(row.code,created);
    } else if (monthly.length && readCents(promotion.monthly_fee)!==tariff)
      conflict(`Le tarif mensuel de la promotion ${row.code} diffère du classeur.`);
    for (const fee of fees) {
      if (fee.kind==='Mensualite') {
        const period = periodByMonth.get(fee.month);
        if (!period || period.due!==fee.due) conflict(`Le calendrier de ${row.code} diffère pour ${fee.month}.`);
        mapped.set(fee.key,{id:period.id,code:row.code,kind:'Mensualite',label:fee.label});
      } else {
        const key = feeMatchKey(promotion.id,fee.kind,fee.label);
        let target = knownFees.get(key);
        if (target && (target.due!==fee.due || readCents(target.amount)!==fee.amount))
          conflict(`Un tarif ponctuel de la promotion ${row.code} diffère du classeur.`);
        if (!target) {
          target = {id:randomUUID(),promotion_id:promotion.id,kind:fee.kind,label:fee.label,amount:money(fee.amount),due:fee.due};
          newFees.push(target);
          knownFees.set(key,target);
        }
        mapped.set(fee.key,{id:target.id,code:row.code,kind:'Ponctuel',label:fee.label});
      }
      const destination = mapped.get(fee.key)!;
      const dedup = row.code+':'+destination.kind+':'+destination.id;
      if (usedFees.has(dedup)) dataError(`Rubrique en double dans ${row.code}.`);
      usedFees.add(dedup);
    }
  }

  if (newSections.length) await c.query(`
    INSERT INTO sections(institution_id,id,code,name)
    SELECT $1,id,code,name FROM jsonb_to_recordset($2) AS r(id uuid,code text,name text)`,[scope,asJson(newSections)]);
  if (newPromotions.length) await c.query(`
    INSERT INTO promotions(institution_id,year_id,id,code,name,level,active,monthly_fee,section_id)
    SELECT $1,$2,id,code,name,level,active,monthly_fee,section_id
    FROM jsonb_to_recordset($3) AS r(id uuid,code text,name text,level integer,active boolean,monthly_fee numeric,section_id uuid)`,
    [scope,year,asJson(newPromotions)]);
  if (newFees.length) await c.query(`
    INSERT INTO promotion_fees(institution_id,id,promotion_id,kind,label,amount,due_date)
    SELECT $1,id,promotion_id,kind,label,amount,due
    FROM jsonb_to_recordset($2) AS r(id uuid,promotion_id uuid,kind text,label text,amount numeric,due date)`,[scope,asJson(newFees)]);
  return {promotions, fees:mapped, created:newPromotions.length, newFees:newFees.length};
}

async function restoreLearners(c:PoolClient, scope:string, year:string, book:Workbook, promotions:Map<string,Promotion>, today:string) {
  const {rows} = await c.query<ExistingLearner>(`
    SELECT l.id,l.matricule,l.nom,l.postnom,l.prenom,l.gender,l.birth_date::text,e.id AS enrollment_id,e.promotion_id
    FROM learners l LEFT JOIN enrollments e ON (e.institution_id,e.learner_id,e.year_id)=(l.institution_id,l.id,$2)
    WHERE l.institution_id=$1 AND l.matricule=ANY($3::text[])`,[scope,year,[...book.students.keys()]]);
  const existing = new Map(rows.map(l=>[l.matricule,l]));
  const newStudents: (Learner & {id:string})[] = [];
  const newEnrollments: (Learner & Enrollment)[] = [];
  const enrollments = new Map<string,{id:string; code:string; fullName:string}>();
  const countsToAdd = new Map<string,number>();
  const checked = new Set<string>();
  for (const row of book.students.values()) {
    const p = promotions.get(row.code);
    if (!p || !book.promotions.has(row.code)) dataError('Une inscription indique une promotion absente du classeur.');
    const previous = existing.get(row.matricule);
    if (previous && (previous.birth_date!==row.birth_date || previous.gender!==row.gender ||
      [previous.nom,previous.postnom,previous.prenom].map(identityKey).join('|')!==
        [row.nom,row.postnom,row.prenom].map(identityKey).join('|')))
      conflict(`Le matricule ${row.matricule} correspond à un autre dossier.`);
    if (previous?.promotion_id && previous.promotion_id!==p.id)
      conflict(`L’inscription de ${row.matricule} se trouve dans une autre promotion.`);
    const learnerId = previous?.id ?? randomUUID();
    const enrollment = previous?.enrollment_id ?? randomUUID();
    if (!previous) newStudents.push({...row,id:learnerId});
    if (!previous?.enrollment_id) {
      if (row.enrolled_on>today || row.birth_date && row.birth_date>today)
        dataError(`Une date du dossier ${row.matricule} est dans le futur.`);
      if (!checked.has(p.id)) {
        const locked = await c.query(`
          SELECT 1 FROM epst_sessions WHERE institution_id=$1 AND promotion_id=$2
          UNION ALL SELECT 1 FROM lmd_sessions WHERE institution_id=$1 AND promotion_id=$2 LIMIT 1`,[scope,p.id]);
        if (locked.rowCount || await periodLocked(c,scope,p.id)) conflict(`La promotion ${p.code} est verrouillée par une délibération.`);
        checked.add(p.id);
      }
      if (row.status==='Actif' && p.capacity!==null) countsToAdd.set(p.id,(countsToAdd.get(p.id)??0)+1);
      newEnrollments.push({...row,id:enrollment,learner_id:learnerId,promotion_id:p.id});
    }
    enrollments.set(row.matricule,{id:enrollment,code:row.code,fullName:[row.nom,row.postnom,row.prenom].filter(Boolean).join(' ')});
  }
  if (countsToAdd.size) {
    const {rows: counts} = await c.query<{id:string;capacity:number;total:number}>(`
      SELECT p.id,p.capacity,count(e.id)::int AS total
      FROM promotions p LEFT JOIN enrollments e ON (e.institution_id,e.promotion_id)=(p.institution_id,p.id) AND e.status='Actif'
      WHERE p.institution_id=$1 AND p.id=ANY($2::uuid[]) GROUP BY p.id,p.capacity`,[scope,[...countsToAdd.keys()]]);
    if (counts.some(p=>p.total+(countsToAdd.get(p.id)??0)>p.capacity)) conflict('Une capacité de promotion serait dépassée.');
  }
  if (newStudents.length) await c.query(`
    INSERT INTO learners(institution_id,id,matricule,nom,postnom,prenom,gender,birth_date,birth_place,address,
      guardian_name,guardian_phone,guardian_phone2,nationality,permanent_number,phone,email,guardian_relation,notes)
    SELECT $1,id,matricule,nom,postnom,prenom,gender,birth_date,birth_place,address,
      guardian_name,guardian_phone,guardian_phone2,nationality,permanent_number,phone,email,guardian_relation,notes
    FROM jsonb_to_recordset($2) AS r(id uuid,matricule text,nom text,postnom text,prenom text,gender text,
      birth_date date,birth_place text,address text,guardian_name text,guardian_phone text,guardian_phone2 text,
      nationality text,permanent_number text,phone text,email text,guardian_relation text,notes text)`,[scope,asJson(newStudents)]);
  if (newEnrollments.length) await c.query(`
    INSERT INTO enrollments(institution_id,year_id,id,learner_id,promotion_id,enrolled_on,status,is_reenrollment,exit_date,exit_reason)
    SELECT $1,$2,id,learner_id,promotion_id,enrolled_on,status,is_reenrollment,exit_date,exit_reason
    FROM jsonb_to_recordset($3) AS r(id uuid,learner_id uuid,promotion_id uuid,enrolled_on date,status text,is_reenrollment boolean,exit_date date,exit_reason text)`,
    [scope,year,asJson(newEnrollments)]);
  return {enrollments, studentCount:newStudents.length,enrollmentCount:newEnrollments.length};
}

async function restoreReceipts(c:PoolClient, scope:string, actor:string,
  school:{name:string;currency_code:string;currency_symbol:string;whole_amounts_only:boolean},
  book:Workbook, fees:Map<string,Due>, enrollments:Map<string,{id:string;code:string;fullName:string}>, today:string) {
  const byReceipt = new Map<string,Map<string,{due:Due;amount:bigint}>>();
  for (const row of book.allocations) {
    const fee = fees.get(row.fee);
    if (!fee || !book.receipts.has(row.receipt)) dataError('Une affectation indique un reçu ou des frais absents.');
    if (school.whole_amounts_only && row.amount%100n) dataError('Les affectations doivent être des montants entiers.');
    const parts = byReceipt.get(row.receipt) ?? new Map();
    const key = portionKey(fee);
    const previous = parts.get(key);
    if (previous && previous.due.code!==fee.code) dataError('Un reçu affecte la même échéance à plusieurs promotions.');
    parts.set(key,{due:fee,amount:row.amount+(previous?.amount??0n)});
    byReceipt.set(row.receipt,parts);
  }
  if (!book.receipts.size) return {receipts:0,allocations:0,alreadyPresent:0};

  const {rows: stored} = await c.query<StoredReceipt>(`
    SELECT r.id,r.enrollment_id,r.number,r.verification_code,r.payment_date::text AS date,r.amount::text,r.method,r.reference,
      r.status,r.cancelled_at,r.cancellation_reason,coalesce(r.snapshot->>'cancelled_by',a.name) AS cancelled_by,
      r.snapshot->>'payer' AS payer,r.snapshot->>'payer_phone' AS payer_phone,r.snapshot->>'cashier' AS cashier,
      r.snapshot->>'observation' AS note,r.snapshot->>'balance_after' AS balance_after,
      coalesce((SELECT jsonb_agg(jsonb_build_object('id',x.fee_id,'kind',x.fee_kind,'amount',x.amount::text))
       FROM receipt_allocations x WHERE (x.institution_id,x.enrollment_id,x.receipt_id)=(r.institution_id,r.enrollment_id,r.id)), '[]'::jsonb) AS allocations
    FROM receipts r LEFT JOIN accounts a ON (a.institution_id,a.id)=(r.institution_id,r.cancelled_by)
    WHERE r.institution_id=$1 AND (r.id=ANY($2::uuid[]) OR r.number=ANY($3::text[]) OR r.verification_code=ANY($4::text[]))`,
    [scope,[...book.receipts.keys()],[...book.receiptNumbers.keys()],[...book.receiptCodes.keys()]]);
  const existing = new Map(stored.map(r=>[r.id,r]));
  const usedNumbers = new Set(stored.map(r=>r.number));
  const usedCodes = new Set(stored.map(r=>r.verification_code));
  const eligible = new Set<string>();
  const planned: {source:Receipt;target:{id:string;code:string;fullName:string};lines:Portion[]}[] = [];
  let alreadyPresent = 0;
  const lastClosing = await cashLastClosing(c,scope);
  for (const source of book.receipts.values()) {
    const target = enrollments.get(source.matricule);
    if (!target) dataError(`Le dossier du reçu ${source.number} est absent du classeur.`);
    const portions = [...(byReceipt.get(source.id)?.values() ?? [])];
    if (!portions.length || portions.reduce((total,x)=>total+x.amount,0n)!==source.amount)
      dataError(`Le total des affectations du reçu ${source.number} diffère du montant payé.`);
    const lines = portions.map(({due,amount})=>({id:due.id,kind:due.kind,label:due.label,amount:money(amount)}));
    const match = existing.get(source.id);
    if (match) {
      if (!sameReceipt(source,match,target.id,lines)) conflict(`Le reçu ${source.number} existe avec des données différentes.`);
      alreadyPresent++;
      continue;
    }
    if (usedNumbers.has(source.number) || usedCodes.has(source.verification_code))
      conflict(`Un numéro ou code du reçu ${source.number} est déjà utilisé.`);
    if (source.payment_date>today || cashDateLocked(lastClosing,source.payment_date,today))
      conflict(`La date du reçu ${source.number} est incompatible avec la caisse ou son annulation.`);
    if (school.whole_amounts_only && source.amount%100n) dataError('Les reçus doivent être en montants entiers.');
    if (portions.some(p=>p.due.code!==target.code))
      conflict(`Le reçu ${source.number} dépend de frais d’une ancienne promotion. Vérifiez son transfert avant la restauration.`);
    planned.push({source,target,lines});
    eligible.add(target.id);
  }
  if (!planned.length) return {receipts:0,allocations:0,alreadyPresent};
  const {rows: balances} = await c.query<{enrollment_id:string;fee_id:string;fee_kind:Due['kind'];remaining:string}>(`
    SELECT enrollment_id,fee_id,fee_kind,remaining::text FROM enrollment_fee_lines
    WHERE institution_id=$1 AND enrollment_id=ANY($2::uuid[])`,[scope,[...eligible]]);
  const balancesByFee = new Map(balances.map(row=>[row.enrollment_id+':'+portionKey({id:row.fee_id,kind:row.fee_kind}),readCents(row.remaining)]));
  const newAllocations = [];
  const newReceipts = [];
  const counters = new Map<number,bigint>();
  for (const {source,target,lines} of planned) {
    for (const line of lines) {
      const key = target.id+':'+portionKey(line);
      const current = balancesByFee.get(key);
      if (current===undefined) conflict(`Une affectation du reçu ${source.number} n’est pas reconnue dans le compte.`);
      if (source.status==='Valide') {
        const remaining = current-readCents(line.amount);
        if (remaining<0n) conflict(`Le reçu ${source.number} dépasse le solde des frais sélectionnés.`);
        balancesByFee.set(key,remaining);
      }
      newAllocations.push({receipt_id:source.id,enrollment_id:target.id,fee_kind:line.kind,fee_id:line.id,amount:line.amount});
    }
    const [,calendar,serial] = source.number.split('-');
    const counter = Number(calendar), sequence = BigInt(serial);
    if (sequence>(counters.get(counter)??0n)) counters.set(counter,sequence);
    newReceipts.push({
      id:source.id,enrollment_id:target.id,number:source.number,verification_code:source.verification_code,
      payment_date:source.payment_date,amount:money(source.amount),method:source.method,reference:source.reference,status:source.status,
      cancelled_at:source.cancelled_at,cancellation_reason:source.cancellation_reason,
      request_hash:createHash('sha256').update('scolia-registry-import:'+source.id).digest('hex'),
      snapshot:{institution:school.name,currency:school.currency_code,symbol:school.currency_symbol,learner:target.fullName,
        promotion:target.code,year:book.year,cashier:source.cashier,payer:source.payer,payer_phone:source.payer_phone,observation:source.note,
        cancelled_by:source.cancelled_by,allocations:lines,balance_after:source.balance_after},
    });
  }
  await c.query(`
    INSERT INTO receipts(institution_id,created_by,id,enrollment_id,number,verification_code,payment_date,amount,method,reference,status,
      cancelled_at,cancelled_by,cancellation_reason,idempotency_key,request_hash,snapshot)
    SELECT $1,$2,id,enrollment_id,number,verification_code,payment_date,amount,method,reference,status,cancelled_at,
      CASE WHEN status='Annule' THEN $2::uuid END,cancellation_reason,id,request_hash,snapshot
    FROM jsonb_to_recordset($3) AS r(id uuid,enrollment_id uuid,number text,verification_code text,payment_date date,amount numeric,method text,
      reference text,status text,cancelled_at timestamptz,cancellation_reason text,request_hash text,snapshot jsonb)`,[scope,actor,asJson(newReceipts)]);
  await c.query(`
    INSERT INTO receipt_allocations(institution_id,receipt_id,enrollment_id,fee_kind,fee_id,amount)
    SELECT $1,receipt_id,enrollment_id,fee_kind,fee_id,amount
    FROM jsonb_to_recordset($2) AS r(receipt_id uuid,enrollment_id uuid,fee_kind text,fee_id uuid,amount numeric)`,[scope,asJson(newAllocations)]);
  await c.query(`
    INSERT INTO receipt_counters(institution_id,calendar_year,last_number)
    SELECT $1,year,sequence FROM jsonb_to_recordset($2) AS r(year int,sequence bigint)
    ON CONFLICT(institution_id,calendar_year) DO UPDATE SET last_number=greatest(receipt_counters.last_number,excluded.last_number)`,
    [scope,asJson([...counters].map(([year,sequence])=>({year,sequence:sequence.toString()})))]);
  return {receipts:newReceipts.length,allocations:newAllocations.length,alreadyPresent};
}

function sameReceipt(source:Receipt, stored:StoredReceipt, enrollmentId:string, lines:Portion[]) {
  if (stored.enrollment_id!==enrollmentId || source.number!==stored.number || source.verification_code!==stored.verification_code ||
    source.payment_date!==stored.date || source.amount!==readCents(stored.amount) || source.method!==stored.method ||
    source.reference!==stored.reference || source.status!==stored.status || dateAt(source.cancelled_at)!==(stored.cancelled_at?.toISOString()??null) ||
    source.cancelled_by!==stored.cancelled_by || source.cancellation_reason!==stored.cancellation_reason ||
    source.note!==stored.note || source.payer!==stored.payer || source.payer_phone!==stored.payer_phone || source.cashier!==stored.cashier ||
    (source.balance_after!==null && source.balance_after!==stored.balance_after) || lines.length!==stored.allocations.length) return false;
  const amounts = new Map(stored.allocations.map(x=>[portionKey(x),readCents(x.amount)]));
  return lines.every(line=>amounts.get(portionKey(line))===readCents(line.amount));
}
