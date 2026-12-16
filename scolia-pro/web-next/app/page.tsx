import Link from 'next/link';
import {Settings} from './access-icons';
import {currentAccount} from '../lib/auth';
import {Form} from './forms';
import {Dashboard} from './dashboard';
import {AccessFrame} from './access-frame';
import {platformEnabled,platformReady} from '../lib/platform-state';
import {ownerSession} from '../lib/platform';
import {redirect} from 'next/navigation';
export const dynamic='force-dynamic';
const roleNames:Record<string,string>={admin:'Administrateur',secretary:'Secrétariat',accountant:'Comptabilité',teacher:'Enseignant',promoter:'Promoteur',staff:'Personnel'};
export default async function Home({searchParams}:{searchParams:Promise<{configured?:string}>}){const a=await currentAccount();const q=await searchParams;
 if(platformEnabled()){if(await ownerSession())redirect('/plateforme');if(!await platformReady())return <AccessFrame title="SCOLIA Pro" description="Initialisation de la plateforme par JP Services."><Link className="access-configuration" href="/plateforme">Créer l’environnement</Link></AccessFrame>;}
 if(!a)return <AccessFrame title="Connexion" description="Connectez-vous à votre établissement.">{q.configured==='1'&&<p className="setup-notice" role="status">Vous pouvez maintenant vous connecter à votre nouvel établissement.</p>}<Form action="login" label="Se connecter" done="/" fields={[{name:'slug',label:'Identifiant de l’établissement'},{name:'email',label:'Adresse e-mail',type:'email'},{name:'password',label:'Mot de passe',type:'password'}]}/><Link className="access-configuration" href="/configuration"><Settings size={19} aria-hidden="true"/>Configuration</Link>{platformEnabled()&&<Link className="access-configuration" href="/plateforme">Connexion super-administrateur</Link>}</AccessFrame>;
 return <div className="workspace"><main id="accueil"><div className="workspace-page-heading"><div><h1>Tableau de bord</h1><p>{a.name} · {roleNames[a.role]}</p></div><span className="workspace-school-name">{a.institution_name}</span></div>{a.access_state==='readonly'&&<p role="status" className="setup-notice">Votre établissement est en lecture seule. Les modifications sont désactivées.</p>}<Dashboard account={a}/></main></div>;
}
