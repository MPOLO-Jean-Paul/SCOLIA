import {NextRequest,NextResponse} from 'next/server';
import {cookies} from 'next/headers';
import {cookieName,currentAccount,digest} from '../../../lib/auth';
import {platformReady} from '../../../lib/platform-state';
import {registryContentType,registryLimit} from '../../../lib/registry-workbook-schema';
import {readRegistryWorkbook,RegistryImportError} from '../../../lib/read-registry-workbook';
import {restoreRegistryWorkbook} from '../../../lib/restore-registry-workbook';

export const runtime = 'nodejs';

const reply = (body: object, status = 200) =>
  NextResponse.json(body,{status,headers:{'Cache-Control':'no-store'}});

export async function POST(req: NextRequest) {
  if (req.headers.get('origin')!==req.nextUrl.origin ||
      req.headers.get('content-type')?.split(';',1)[0].trim().toLowerCase()!==registryContentType)
    return reply({error:'Origine ou type de contenu non autorisé.'},403);
  const mode = req.nextUrl.searchParams.get('mode');
  if (mode!=='preview' && mode!=='apply') return reply({error:'Choisissez la simulation ou l’import.'},400);
  const length = req.headers.get('content-length');
  if (length!==null && (!/^\d+$/.test(length) || Number(length)>registryLimit))
    return reply({error:'Classeur trop volumineux. Importez une promotion ou un mois à la fois.'},413);

  try {
    if (!await platformReady()) return reply({error:'La plateforme doit être initialisée par JP Services.'},423);
    const account = await currentAccount();
    const token = (await cookies()).get(cookieName)?.value;
    if (!account || !token) return reply({error:'Connexion requise.'},401);
    if (account.role!=='admin') return reply({error:'L’import est réservé à l’administrateur.'},403);
    if (account.access_state!=='active') return reply({error:'L’établissement est indisponible en écriture.'},423);
    if (!req.body) return reply({error:'Choisissez un classeur Excel.'},400);

    const reader = req.body.getReader();
    const chunks: Uint8Array[] = [];
    let size = 0;
    try {
      for (;;) {
        const {value,done} = await reader.read();
        if (done) break;
        size += value.byteLength;
        if (size>registryLimit) {
          await reader.cancel().catch(()=>{});
          return reply({error:'Classeur trop volumineux. Importez une promotion ou un mois à la fois.'},413);
        }
        chunks.push(value);
      }
    } catch {
      return reply({error:'Le transfert du classeur a été interrompu.'},400);
    } finally {
      reader.releaseLock();
    }
    if (!size) return reply({error:'Le classeur est vide.'},400);
    const book = await readRegistryWorkbook(Buffer.concat(chunks,size));
    return reply(await restoreRegistryWorkbook(book, account, digest(token), mode==='apply'));
  } catch(error) {
    if (error instanceof RegistryImportError) return reply({error:error.message},error.status);
    // Les diagnostics ne contiennent ni cellule, ni identifiant de session, ni requête SQL.
    console.error('registry-import failed',error instanceof Error ? error.name : 'unknown');
    return reply({error:'Le service central n’a pas pu confirmer l’import. Relancez la simulation.'},503);
  }
}
