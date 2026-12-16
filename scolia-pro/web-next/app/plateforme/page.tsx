import Link from 'next/link';
import {notFound} from 'next/navigation';
import {AccessFrame} from '../access-frame';
import {PlatformAccess} from './controls';
import {OwnerWorkspace} from './workspace';
import {ownerSession} from '../../lib/platform';
import {platformEnabled,platformReady} from '../../lib/platform-state';
import {db} from '../../lib/db';
export const dynamic='force-dynamic';
export const metadata={robots:{index:false,follow:false,nocache:true}};
export default async function Platform({searchParams}:{searchParams:Promise<{reset?:string}>}){
 if(!platformEnabled())notFound();
 const ready=await platformReady(),owner=await ownerSession(),q=await searchParams;
 if(!ready)return <AccessFrame title="Créer l’environnement" description="Initialisation unique de SCOLIA · JP Services"><PlatformAccess mode="setup"/></AccessFrame>;
 if(q.reset==='1')return <AccessFrame title="Récupérer mon accès" description="Votre clé de secours et votre Authenticator sont nécessaires."><PlatformAccess mode="reset"/></AccessFrame>;
 if(!owner)return <AccessFrame title="Super-administration" description="Accès réservé à JP Services."><PlatformAccess mode="login"/><Link href="/plateforme?reset=1">Mot de passe oublié</Link><Link className="access-configuration" href="/">Connexion établissement</Link></AccessFrame>;
 const {rows}=await db().query("SELECT i.id,i.name,i.slug,i.kind,i.access_state AS state,i.created_at::text AS created_at,(SELECT count(*)::int FROM accounts a WHERE a.institution_id=i.id) AS accounts FROM institutions i ORDER BY i.name,i.id");
 const audit=await db().query("SELECT a.id::text,a.action,a.previous_state,a.next_state,a.created_at::text,i.name AS school FROM platform_audit a LEFT JOIN institutions i ON i.id=a.institution_id ORDER BY a.id DESC LIMIT 50");
 return <OwnerWorkspace owner={owner} schools={rows} audit={audit.rows}/>;
}
