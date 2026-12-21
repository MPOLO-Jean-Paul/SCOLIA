import {balanceHeader, registryHeaders, registryVersion} from './registry-workbook-schema';
import {RegistryImportError,spreadsheetRows} from './registry-spreadsheet';
export {RegistryImportError};

const uuidPattern = /^[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$/i;
const promotionCode = /^[A-Z0-9]{1,4}$/;
const datePattern = /^\d{4}-\d{2}-\d{2}$/;
const monthPattern = /^\d{4}-(0[1-9]|1[0-2])$/;
const validPhone = (value: string) => !value || /^\d{10}$/.test(value);
const date = (value: string) => datePattern.test(value) && !isNaN(Date.parse(value))
  && new Date(value+'T00:00:00Z').toISOString().slice(0,10) === value;
const dateOrEmpty = (value: string) => !value || date(value);
const timestamp = (value: string) => /^\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(?:\.\d{1,7})?Z$/.test(value)
  && date(value.slice(0,10)) && !isNaN(Date.parse(value));
const optional = (value: string) => value || null;
const booleanText = (value: string) => value==='Oui' || value==='Non';
const allowedMethods = new Set(['Especes','MobileMoney','Banque','Cheque','Autre']);
const enrollmentStatus: Record<string,string> = {Actif:'Actif',Suspendu:'Suspendu',Sorti:'Sorti',Diplome:'Diplômé',Transfere:'Transféré'};
const feeKinds = new Set(['Mensualite','Inscription','Examen','Autre']);

export const money = (cents: bigint) => (cents/100n).toString()+'.'+(cents%100n).toString().padStart(2,'0');
export function readCents(value: string): bigint {
  if (!/^\d{1,14}(\.\d{1,2})?$/.test(value)) throw new RegistryImportError('Montant invalide dans le classeur.');
  const [whole, fractional = ''] = value.split('.');
  return BigInt(whole)*100n+BigInt(fractional.padEnd(2,'0'));
}
function workbookMoney(value: string, canBeZero = true) {
  const amount = readCents(value);
  if (amount > 100000000000000n || (!canBeZero && amount === 0n))
    throw new RegistryImportError('Montant hors limites dans le classeur.');
  return amount;
}

export async function readRegistryWorkbook(bytes: Buffer) {
  const parts = await spreadsheetRows(bytes,['NOTICE',...Object.keys(registryHeaders)]);
  const notice = parts.get('NOTICE')!;
  const year = notice.get(2)?.get(2);
  const currency = notice.get(7)?.get(2);
  if (notice.get(1)?.get(1) !== registryVersion || typeof year !== 'string' || !/^\d{4}-\d{4}$/.test(year) ||
      typeof currency !== 'string' || !/^[A-Z]{3}$/.test(currency))
    throw new RegistryImportError('Choisissez un classeur SCOLIA Registre 2 avec son année et sa devise.');

  const hasInventory = Array.from({length:7},(_,i)=>notice.has(i+10)).some(Boolean);
  function rows<T>(name: keyof typeof registryHeaders, parse: (values: string[]) => T): T[] {
    const sheet = parts.get(name)!;
    const headers = registryHeaders[name];
    const headerRow = sheet.get(4);
    if (!headerRow || headers.some((header,i)=>headerRow.get(i+1)!==header))
      throw new RegistryImportError(`Feuille ${name} ou colonnes manquantes.`);
    const columns = headers.length+(name==='PAIEMENTS' && headerRow.get(headers.length+1)===balanceHeader ? 1 : 0);
    const result: T[] = [];
    for (const [number,row] of sheet) {
      if (number<5) continue;
      const values = Array.from({length:columns},(_,i)=>(row.get(i+1)??'').trim());
      if (values.some(value=>value.length>4000))
        throw new RegistryImportError(`${name}, ligne ${number} : texte trop long.`);
      if (values.every(value=>!value)) continue;
      try { result.push(parse(values)); }
      catch (error) {
        if (error instanceof RegistryImportError)
          throw new RegistryImportError(`${name}, ligne ${number} : ${error.message}`);
        throw error;
      }
    }
    if (hasInventory) {
      const expected = notice.get(11+Object.keys(registryHeaders).indexOf(name));
      if (expected?.get(1)!==name || expected.get(2)!==String(result.length))
        throw new RegistryImportError('Le nombre de lignes de '+name+' ne correspond pas à l’export. Récupérez le classeur original.');
    }
    return result;
  }
  const requireRow = (valid: boolean, detail: string) => {
    if (!valid) throw new RegistryImportError(detail);
  };
  const promotions = rows('PROMOTIONS', ([code,name,section,level,label,,,active]) => {
    requireRow(promotionCode.test(code) && !!name && name.length<=120 && section.length<=120 &&
      /^\d{1,2}$/.test(level) && label===year && ['Active','Inactive'].includes(active),'promotion invalide.');
    return {code,name,section:optional(section),level:Number(level),active:active==='Active'};
  });
  const students = rows('APPRENANTS', ([matricule,nom,postnom,prenom,gender,birth,birth_place,code,guardian_name,guardian_phone,
    guardian_phone2,enrolled_on,label,status,address,nationality,permanent_number,phone,email,guardian_relation,notes,
    exit_date,exit_reason,reenrolled]) => {
    requireRow(!!matricule && matricule.length<=80 && !!nom && [nom,postnom,prenom].every(v=>v.length<=160)
      && ['F','M','Inconnu'].includes(gender) && promotionCode.test(code) && label===year && Object.hasOwn(enrollmentStatus,status)
      && dateOrEmpty(birth) && date(enrolled_on) && dateOrEmpty(exit_date) && (!exit_date || exit_date>=enrolled_on)
      && validPhone(guardian_phone) && validPhone(guardian_phone2) && booleanText(reenrolled),'dossier ou inscription invalide.');
    return {matricule,nom,postnom,prenom,gender:gender==='Inconnu'?null:gender,birth_date:optional(birth),birth_place:optional(birth_place),
      code,guardian_name:optional(guardian_name),guardian_phone:optional(guardian_phone),guardian_phone2:optional(guardian_phone2),
      enrolled_on,status:enrollmentStatus[status],address:optional(address),nationality:optional(nationality),
      permanent_number:optional(permanent_number),phone:optional(phone),email:optional(email),guardian_relation:optional(guardian_relation),
      notes:optional(notes),exit_date:optional(exit_date),exit_reason:optional(exit_reason),is_reenrollment:reenrolled==='Oui'};
  });
  rows('CATEGORIES', ([name,fee,due,active,order]) => {
    requireRow(!!name && dateOrEmpty(due) && booleanText(active) && /^\d+$/.test(order),'catégorie invalide.');
    return workbookMoney(fee);
  });
  const fees = rows('FRAIS', ([key,code,kind,month,,label,amount,due,order]) => {
    requireRow(!!key && key.length<=80 && promotionCode.test(code) && feeKinds.has(kind) && !!label && label.length<=180 &&
      (kind==='Mensualite'?monthPattern.test(month):!month) && date(due) && /^\d+$/.test(order),'frais ou échéance invalide.');
    return {key,code,kind,month,label,amount:workbookMoney(amount),due};
  });
  const receipts = rows('PAIEMENTS', ([id,number,verification_code,matricule,payment_date,paid,method,reference,payer,
    payer_phone,note,cashier,status,cancelled_at,cancelled_by,cancellation_reason,balance = '']) => {
    requireRow(uuidPattern.test(id) && /^RC-\d{4}-\d{6,18}$/.test(number) && /^[A-Z0-9]{6,36}$/.test(verification_code) &&
      !!matricule && date(payment_date) && allowedMethods.has(method) && (method==='Especes'||!!reference)
      && [reference,payer,payer_phone,note,cashier,cancelled_by,cancellation_reason].every(v=>v.length<=500)
      && (status==='Valide' ? !(cancelled_at||cancelled_by||cancellation_reason) :
        status==='Annule' && timestamp(cancelled_at) && !!cancelled_by && cancellation_reason.length>=5),'reçu invalide.');
    return {id:id.toLowerCase(),number,verification_code,matricule,payment_date,amount:workbookMoney(paid,false),
      method,reference:optional(reference),payer:optional(payer),payer_phone:optional(payer_phone),note:optional(note),
      cashier:optional(cashier),status,cancelled_at:optional(cancelled_at),cancelled_by:optional(cancelled_by),
      cancellation_reason:optional(cancellation_reason),balance_after:balance ? money(workbookMoney(balance)) : null};
  });
  const allocations = rows('AFFECTATIONS', ([receipt,fee,amount]) => {
    requireRow(uuidPattern.test(receipt) && !!fee && fee.length<=80,'reçu ou frais invalide.');
    return {receipt:receipt.toLowerCase(),fee,amount:workbookMoney(amount,false)};
  });
  function unique<T>(items: T[], key: (item:T)=>string, message:string): Map<string,T> {
    const index = new Map<string,T>();
    for (const item of items) {
      if (index.has(key(item))) throw new RegistryImportError(message);
      index.set(key(item),item);
    }
    return index;
  }
  return {year,currency,
    promotions:unique(promotions,row=>row.code,'Code de promotion en double.'),
    students:unique(students,row=>row.matricule,'Matricule en double.'),
    fees:unique(fees,row=>row.key,'Clé de frais en double.'),
    receipts:unique(receipts,row=>row.id,'Clé de reçu en double.'),
    receiptNumbers:unique(receipts,row=>row.number,'Numéro de reçu en double.'),
    receiptCodes:unique(receipts,row=>row.verification_code,'Code de vérification en double.'),
    allocations};
}

export type Workbook = Awaited<ReturnType<typeof readRegistryWorkbook>>;
