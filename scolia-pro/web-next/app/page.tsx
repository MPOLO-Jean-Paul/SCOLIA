import Link from 'next/link';
import {currentAccount} from '../lib/auth';
import {Form} from './forms';
import {Dashboard} from './dashboard';
export const dynamic='force-dynamic';
const roleNames:Record<string,string>={admin:'Administrateur',secretary:'Secrétariat',accountant:'Comptabilité',teacher:'Enseignant',promoter:'Promoteur',staff:'Personnel'};
export default async function Home(){const a=await currentAccount();
 if(!a)return <main className="auth"><div className="auth-brand"><img src="/scolia.svg" alt="" width="68" height="68"/><h1>SCOLIA Pro</h1><p>Gestion scolaire centralisée</p><p>Un espace de travail sécurisé pour votre établissement.</p></div><section><h1>Connexion</h1><p>Connectez-vous à votre établissement.</p><Form action="login" label="Se connecter" done="/" fields={[{name:'slug',label:'Identifiant de l’établissement'},{name:'email',label:'Adresse e-mail',type:'email'},{name:'password',label:'Mot de passe',type:'password'}]}/><Link href="/activation">Activer un compte invité</Link></section></main>;
 return <div className="workspace"><main id="accueil"><h1>Tableau de bord</h1><p>{a.name} · {roleNames[a.role]}</p><Dashboard account={a}/></main></div>;
}
