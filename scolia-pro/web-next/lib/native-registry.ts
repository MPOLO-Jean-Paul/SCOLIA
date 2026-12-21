import {readCents} from './read-registry-workbook';
import ExcelJS from 'exceljs';
import type {PoolClient} from 'pg';
import type {Account} from './auth';
import {tx} from './db';

import {registryContentType,registryHeaders,registryLimit,registryVersion,balanceHeader} from './registry-workbook-schema';
export {registryContentType};
type Filter = {promotion: string | null; month: string | null; terms: string[]; page: number};
type RegistryResult = {status: number; error?: string; bytes?: Uint8Array<ArrayBuffer>; data?: object};
type WorkbookFinance = {currency: string; promotionIds: string[]; categories: unknown[][]; fees: unknown[][]; receipts: unknown[][]; allocations: unknown[][]};
const canRead = (role: string) => role === 'admin' || role === 'secretary';

function filterOf(body: Record<string, unknown>): Filter | null {
  const {promotion, month, q = '', page = 1} = body;
  if ((promotion != null && (typeof promotion !== 'string' || !/^[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$/i.test(promotion))) ||
      (month != null && (typeof month !== 'string' || !/^[1-9][0-9]{3}-(0[1-9]|1[0-2])$/.test(month))) ||
      typeof q !== 'string' || q.length > 100 ||
      typeof page !== 'number' || !Number.isSafeInteger(page) || page < 1) return null;
  return {promotion: promotion ?? null, month: month ? month + '-01' : null,
    terms: q.trim().split(/\s+/).filter(Boolean).slice(0, 8), page};
}

const filteredEnrollments = `FROM enrollments e
 JOIN learners l ON (l.institution_id,l.id)=(e.institution_id,e.learner_id)
 JOIN promotions p ON (p.institution_id,p.year_id,p.id)=(e.institution_id,e.year_id,e.promotion_id)
 WHERE e.institution_id=$1 AND e.year_id=$2
 AND ($3::uuid IS NULL OR e.promotion_id=$3)
 AND ($4::date IS NULL OR e.enrolled_on >= $4 AND e.enrolled_on < ($4 + interval '1 month'))
 AND NOT EXISTS (SELECT FROM unnest($5::text[]) AS t(term)
 WHERE strpos(upper(concat_ws(' ',l.nom,l.postnom,l.prenom,l.matricule,e.anonymous_code)),upper(t.term))=0)`;

async function currentYear(c: PoolClient, institution: string) {
  const {rows: [year]} = await c.query<{id:string;label:string;start:string;end:string}>(
    'SELECT id,label,start_date::text AS start,end_date::text AS end FROM academic_years WHERE institution_id=$1 AND is_current', [institution]);
  return year;
}

export async function nativeRegistry(action: string, body: Record<string, unknown>, account: Account): Promise<RegistryResult> {
  if (!canRead(account.role)) return {status:403,error:'Votre rôle ne permet pas de consulter le registre.'};
  // Le classeur contient aussi les coordonnées des responsables.
  if (action === 'registry-export' && account.role !== 'admin')
    return {status:403,error:'L’export réimportable est réservé à l’administrateur.'};
  const filter = filterOf(body);
  if (!filter) return {status:400,error:'Filtre de registre invalide.'};
  return tx(async c => {
    await c.query('SET TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY');
    const institution = account.institution_id;
    const year = await currentYear(c, institution);
    if (!year) return {status:409,error:'L’administrateur doit définir l’année scolaire courante.'};
    const {rows: promotions} = await c.query(
      `SELECT p.id,p.code,p.name,s.name AS section,p.level,p.active FROM promotions p
       LEFT JOIN sections s ON (s.institution_id,s.id)=(p.institution_id,p.section_id)
       WHERE p.institution_id=$1 AND p.year_id=$2 ORDER BY p.code`, [institution,year.id]);
    if (filter.promotion && !promotions.some(p => p.id === filter.promotion))
      return {status:404,error:'Promotion introuvable dans l’année en cours.'};
    const params = [institution,year.id,filter.promotion,filter.month,filter.terms];
    if (action === 'registry-export') {
      const {rows} = await c.query(`SELECT l.matricule,l.nom,l.postnom,l.prenom,l.gender,l.birth_date::text,l.birth_place,
        p.code,l.guardian_name,l.guardian_phone,l.guardian_phone2,e.enrolled_on::text,e.status,l.address,e.is_reenrollment,
        l.nationality,l.permanent_number,l.phone,l.email,l.guardian_relation,l.notes,e.exit_date::text,e.exit_reason
        ${filteredEnrollments} ORDER BY p.code,e.enrolled_on,l.nom,l.postnom,l.prenom,l.id`, params);
      const finance = body.version === 2 ? await registryFinance(c, params) : undefined;
      if (finance === null) return {status:409,error:'Vérifiez les montants et les frais associés aux reçus avant d’exporter.'};
      const bytes = await registryWorkbook(account.institution_name,year.label,
        promotions.filter(p => !filter.promotion || p.id === filter.promotion || finance?.promotionIds.includes(p.id)),rows,finance);
      if (bytes.byteLength > registryLimit)
        return {status:413,error:'Classeur volumineux. Exportez une promotion ou un mois à la fois.'};
      return {status:200,bytes};
    }
    const {rows: counts} = await c.query<{code:string;count:number}>(
      `SELECT p.code,count(*)::int AS count ${filteredEnrollments} GROUP BY p.code ORDER BY p.code`,params);
    const total = counts.reduce((sum,row) => sum + row.count, 0);
    const page = Math.min(filter.page, Math.max(1, Math.ceil(total / 50)));
    const {rows: items} = await c.query(
      `SELECT l.nom,l.postnom,l.prenom,p.code AS promotion,e.anonymous_code,e.enrolled_on::text
        ${filteredEnrollments}
        ORDER BY p.code,e.enrolled_on,l.nom,l.postnom,l.prenom,l.id LIMIT 50 OFFSET $6`, [...params,(page-1)*50]);
    return {status:200,data:{year,promotions:promotions.map(({id,code,name}) => ({id,code,name})),
      counts,total,page,items,more:page*50<total,canExport:account.role==='admin',canImport:account.role==='admin'&&account.access_state==='active'}};
  });
}

const monthlyKey = (promotion: string, period: string) => `${promotion}/${period}`;
const monthName = new Intl.DateTimeFormat('fr-FR',{timeZone:'UTC',month:'long',year:'numeric'});
const categoryKey = (name: string) => name.trim().toUpperCase().normalize('NFD').replace(/\p{Mn}/gu,'').replace(/\s+/g,' ').normalize('NFC');

async function registryFinance(c: PoolClient, params: (string | string[] | null)[]): Promise<WorkbookFinance | null> {
  const {rows: [school]} = await c.query<{currency_code:string}>('SELECT currency_code FROM institutions WHERE id=$1', [params[0]]);
  const selected = `WITH selected AS (SELECT e.institution_id,e.id,e.promotion_id,l.matricule ${filteredEnrollments})`;
  const {rows: receipts} = await c.query(`${selected}
    SELECT r.id,r.number,r.verification_code,s.matricule,r.payment_date::text AS date,r.amount::text,r.method,r.reference,
      r.snapshot->>'payer' AS payer,r.snapshot->>'payer_phone' AS payer_phone,r.snapshot->>'cashier' AS cashier,
      r.snapshot->>'observation' AS observation,r.snapshot->>'balance_after' AS balance_after,
      r.status,r.cancelled_at,coalesce(r.snapshot->>'cancelled_by',actor.name) AS cancelled_by,r.cancellation_reason
    FROM selected s JOIN receipts r ON (r.institution_id,r.enrollment_id)=(s.institution_id,s.id)
    LEFT JOIN accounts actor ON (actor.institution_id,actor.id)=(r.institution_id,r.cancelled_by)
    ORDER BY r.payment_date,r.number`, params);
  const {rows: allocations} = await c.query(`${selected}
    SELECT a.receipt_id,a.fee_kind,a.fee_id,a.amount::text,s.promotion_id
    FROM selected s JOIN receipt_allocations a ON (a.institution_id,a.enrollment_id)=(s.institution_id,s.id)
    ORDER BY a.receipt_id,a.fee_kind,a.fee_id`, params);
  const oneTimeIds = [...new Set(allocations.filter(a => a.fee_kind === 'Ponctuel').map(a => a.fee_id as string))];
  const {rows: monthly} = await c.query(`
    SELECT p.id AS promotion_id,p.code,b.id,b.month_start::text AS month,b.due_date::text AS due,
      p.monthly_fee::text AS amount,row_number() OVER(PARTITION BY p.id ORDER BY b.month_start) AS position
    FROM promotions p JOIN billing_periods b ON (b.institution_id,b.year_id)=(p.institution_id,p.year_id)
    WHERE p.institution_id=$1 AND p.year_id=$2 AND ($3::uuid IS NULL OR p.id=$3)
    ORDER BY p.code,b.month_start`, params.slice(0,3));
  const {rows: oneTime} = await c.query(`
    SELECT f.id,p.id AS promotion_id,p.code,f.kind,f.label,f.amount::text,f.due_date::text AS due,
      100+row_number() OVER(PARTITION BY p.id ORDER BY f.due_date,f.label,f.id) AS position,
      ($3::uuid IS NULL OR p.id=$3 OR f.id=ANY($4::uuid[])) AS included
    FROM promotions p JOIN promotion_fees f ON (f.institution_id,f.promotion_id)=(p.institution_id,p.id)
    WHERE p.institution_id=$1 AND p.year_id=$2
    ORDER BY f.kind,f.label,p.code,f.id`, [...params.slice(0,3),oneTimeIds]);
  // The web catalog defines one-time fees per promotion. Native accounts require a category.
  const categoryNames = new Set<string>();
  const categoryByFee = new Map<string,{name:string;amount:string;order:number;included:boolean}>();
  const oneTimeFees = [];
  for (const f of oneTime) {
    const key = f.kind+'\n'+f.label;
    let category = categoryByFee.get(key);
    if (!category) {
      const label = f.label.trim();
      const root = /^MENSUALIT/.test(categoryKey(label)) ? f.kind+' · '+label : label;
      let name = root.slice(0,80);
      for (let n=2; categoryNames.has(categoryKey(name)); n++) {
        const suffix = ' · '+n;
        name = root.slice(0,80-suffix.length)+suffix;
      }
      category = {name,amount:f.amount,order:categoryByFee.size+1,included:false};
      categoryNames.add(categoryKey(name));
      categoryByFee.set(key,category);
    }
    if (f.included) {
      category.included = true;
      oneTimeFees.push([f.id,f.code,f.kind,null,category.name,f.label,f.amount,f.due,f.position]);
    }
  }
  const fees = [
    ...monthly.map(f => {
      const label = monthName.format(new Date(f.month+'T00:00:00Z'));
      return [monthlyKey(f.promotion_id,f.id),f.code,'Mensualite',f.month.slice(0,7),null,
        label[0].toLocaleUpperCase('fr-FR')+label.slice(1),f.amount,f.due,f.position];
    }),
    ...oneTimeFees,
  ];
  const assignments = allocations.map(a => [
    a.receipt_id,a.fee_kind === 'Mensualite' ? monthlyKey(a.promotion_id,a.fee_id) : a.fee_id,a.amount,
  ]);
  const feeKeys = new Set(fees.map(f => f[0]));
  const remaining = new Map<string,bigint>(receipts.map(r => [r.id,readCents(r.amount)] as const));
  for (const [receipt,fee,amount] of assignments) {
    const total = remaining.get(receipt);
    if (!feeKeys.has(fee) || total === undefined) return null;
    remaining.set(receipt,total-readCents(amount));
  }
  if ([...remaining.values()].some(amount => amount !== 0n)) return null;
  return {
    currency: school.currency_code,
    promotionIds: [...new Set(oneTime.filter(f=>f.included).map(f=>f.promotion_id))],
    categories: [...categoryByFee.values()].filter(c=>c.included).map(c=>[c.name,c.amount,null,'Oui',c.order]),
    fees, allocations: assignments,
    receipts: receipts.map(r => [r.id,r.number,r.verification_code,r.matricule,r.date,r.amount,r.method,r.reference,
      r.payer,r.payer_phone,r.observation,r.cashier,r.status,r.cancelled_at?.toISOString(),r.cancelled_by,r.cancellation_reason,r.balance_after]),
  };
}

async function registryWorkbook(school: string, year: string, promotions: Record<string, unknown>[],
  rows: Record<string, unknown>[], finance?: WorkbookFinance) {
  const workbook = new ExcelJS.Workbook();
  const notice = workbook.addWorksheet('NOTICE');
  notice.addRows([
    [finance ? registryVersion : 'SCOLIA REGISTRE 1'], ['Année scolaire',year], [school],
    ['Données → Importation du classeur. Simulez l’import dans une année de même libellé.'],
    ['Registre des promotions, dossiers et inscriptions. Conservez ce fichier dans un dossier autorisé.'],
  ]);
  if (finance) {
    notice.getCell('A5').value = 'Registre des promotions, dossiers, inscriptions, frais et reçus. Conservez ce fichier dans un dossier autorisé.';
    notice.getRow(10).values = ['Contrôle du registre','Lignes'];
    notice.getColumn(2).width = 18;
    notice.getRow(7).values = ['Devise',finance.currency];
    notice.getCell('A8').value = 'Importez les onglets ensemble. Les reçus annulés sont conservés dans l’historique, hors des totaux encaissés.';
  }
  notice.getColumn(1).width = 85;
  function sheet(name: string, headers: string[], data: unknown[][]) {
    const sheet = workbook.addWorksheet(name, {views:[{state:'frozen',ySplit:4}]});
    sheet.getCell('A1').value = name;
    sheet.getRow(4).values = headers;
    sheet.getRow(4).font = {bold:true};
    headers.forEach((header,index) => {sheet.getColumn(index+1).width = Math.max(header.length+4,15);});
    if (finance) notice.addRow([name,String(data.length)]);
    sheet.addRows(data.map(row => row.map(cell => cell == null ? '' : String(cell))));
    sheet.autoFilter = {from:{row:4,column:1},to:{row:Math.max(4,sheet.rowCount),column:headers.length}};
  }
  sheet('PROMOTIONS',registryHeaders.PROMOTIONS,
    promotions.map(p => [p.code,p.name,p.section,p.level,year,null,null,p.active?'Active':'Inactive']));
  sheet('APPRENANTS',registryHeaders.APPRENANTS,
  rows.map(r => [r.matricule,r.nom,r.postnom,r.prenom,r.gender??'Inconnu',r.birth_date,r.birth_place,r.code,
    r.guardian_name,r.guardian_phone,r.guardian_phone2,r.enrolled_on,year,
    r.status==='Diplômé'?'Diplome':r.status==='Transféré'?'Transfere':r.status,r.address,
    r.nationality,r.permanent_number,r.phone,r.email,r.guardian_relation,r.notes,r.exit_date,r.exit_reason,r.is_reenrollment?'Oui':'Non']));
  if (finance) {
    sheet('CATEGORIES',registryHeaders.CATEGORIES,finance.categories);
    sheet('FRAIS',registryHeaders.FRAIS,finance.fees);
    sheet('PAIEMENTS',[...registryHeaders.PAIEMENTS,balanceHeader],finance.receipts);
    sheet('AFFECTATIONS',registryHeaders.AFFECTATIONS,finance.allocations);
  }
  const contents = await workbook.xlsx.writeBuffer();
  const result = new Uint8Array(contents.byteLength);
  result.set(new Uint8Array(contents));
  return result;
}
