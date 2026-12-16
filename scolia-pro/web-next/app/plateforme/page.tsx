import Link from 'next/link';
import {notFound} from 'next/navigation';
import {AccessFrame} from '../access-frame';
import {PlatformAccess,SchoolControls} from './controls';
import {ownerSession} from '../../lib/platform';
import {platformEnabled,platformReady} from '../../lib/platform-state';
import {db} from '../../lib/db';
export const dynamic='force-dynamic';
export default async function Platform({searchParams}:{searchParams:Promise<{reset?:string}>}){
 if(!platformEnabled())notFound();
 const ready=await platformReady(),owner=await ownerSession(),q=await searchParams;
 if(!ready)return <AccessFrame title="Créer l’environnement" description="Initialisation unique de SCOLIA · JP Services"><PlatformAccess mode="setup"/></AccessFrame>;
 if(q.reset==='1')return <AccessFrame title="Récupérer mon accès" description="Votre clé de secours et votre Authenticator sont nécessaires."><PlatformAccess mode="reset"/></AccessFrame>;
 if(!owner)return <AccessFrame title="Super-administration" description="Accès réservé à JP Services."><PlatformAccess mode="login"/><Link href="/plateforme?reset=1">Mot de passe oublié</Link><Link className="access-configuration" href="/">Connexion établissement</Link></AccessFrame>;
 const {rows}=await db().query("SELECT i.id,i.name,i.slug,i.kind,i.access_state AS state,(SELECT count(*)::int FROM accounts a WHERE a.institution_id=i.id) AS accounts FROM institutions i ORDER BY i.name,i.id");
 return <main className="workspace"><div className="workspace-page-heading"><div><h1>Administration générale</h1><p>{owner.name} · JP Services</p></div></div><SchoolControls schools={rows}/></main>;
}
