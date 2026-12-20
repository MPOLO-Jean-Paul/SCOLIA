import ExcelJS from 'exceljs';
import type {PoolClient} from 'pg';
import type {Account} from './auth';
import {tx} from './db';

const xlsx = 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet';
type Filter = {promotion: string | null; month: string | null; terms: string[]; page: number};
type RegistryResult = {status: number; error?: string; bytes?: Uint8Array<ArrayBuffer>; data?: object};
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
        p.code,l.guardian_name,l.guardian_phone,l.guardian_phone2,e.enrolled_on::text,e.status,l.address,e.is_reenrollment
        ${filteredEnrollments} ORDER BY p.code,e.enrolled_on,l.nom,l.postnom,l.prenom,l.id`, params);
      const bytes = await registryWorkbook(account.institution_name,year.label,
        promotions.filter(p => !filter.promotion || p.id === filter.promotion),rows);
      if (bytes.byteLength > 4 * 1024 * 1024)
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
      counts,total,page,items,more:page*50<total,canExport:account.role==='admin'}};
  });
}

async function registryWorkbook(school: string, year: string, promotions: Record<string, unknown>[],
  rows: Record<string, unknown>[]) {
  const workbook = new ExcelJS.Workbook();
  const notice = workbook.addWorksheet('NOTICE');
  notice.addRows([
    ['SCOLIA REGISTRE 1'], ['Année scolaire',year], [school],
    ['Données → Importation du classeur. Simulez l’import dans une année de même libellé.'],
    ['Registre des promotions, dossiers et inscriptions. Conservez ce fichier dans un dossier autorisé.'],
  ]);
  notice.getColumn(1).width = 85;
  function sheet(name: string, headers: string[], data: unknown[][]) {
    const sheet = workbook.addWorksheet(name, {views:[{state:'frozen',ySplit:4}]});
    sheet.getCell('A1').value = name;
    sheet.getRow(4).values = headers;
    sheet.getRow(4).font = {bold:true};
    headers.forEach((header,index) => {sheet.getColumn(index+1).width = Math.max(header.length+4,15);});
    sheet.addRows(data.map(row => row.map(cell => cell == null ? '' : String(cell))));
    sheet.autoFilter = {from:{row:4,column:1},to:{row:Math.max(4,sheet.rowCount),column:headers.length}};
  }
  sheet('PROMOTIONS',['Code','Désignation','Section','Niveau','Année','Mensualité','Total annuel','Activation'],
    promotions.map(p => [p.code,p.name,p.section,p.level,year,null,null,p.active?'Active':'Inactive']));
  sheet('APPRENANTS',['Matricule','Nom','Post-nom','Prénom','Sexe','Naissance','Lieu','Promotion','Parent / tuteur',
    'Contact 1','Contact 2','Inscription','Année','Statut','Adresse','Nationalité','Numéro permanent','Téléphone apprenant',
    'Courriel','Lien tuteur','Notes','Date de sortie','Motif de sortie','Réinscription'],
  rows.map(r => [r.matricule,r.nom,r.postnom,r.prenom,r.gender??'Inconnu',r.birth_date,r.birth_place,r.code,
    r.guardian_name,r.guardian_phone,r.guardian_phone2,r.enrolled_on,year,
    r.status==='Diplômé'?'Diplome':r.status==='Transféré'?'Transfere':r.status,r.address,
    null,null,null,null,null,null,null,null,r.is_reenrollment?'Oui':'Non']));
  const contents = await workbook.xlsx.writeBuffer();
  const result = new Uint8Array(contents.byteLength);
  result.set(new Uint8Array(contents));
  return result;
}

export const registryContentType = xlsx;
