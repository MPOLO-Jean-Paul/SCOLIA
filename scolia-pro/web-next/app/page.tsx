import Link from 'next/link';
import {currentAccount} from '../lib/auth';
import {db} from '../lib/db';
import {Form} from './forms';
import {Catalog} from './catalog';
import {Learners} from './learners';
import {Dashboard} from './dashboard';
export const dynamic='force-dynamic';
const roleNames:Record<string,string>={admin:'Administrateur',secretary:'Secrétariat',accountant:'Comptabilité',teacher:'Enseignant',promoter:'Promoteur',staff:'Personnel'};
export default async function Home({searchParams}:{searchParams:Promise<{page?:string;promotion?:string;status?:string}>}){const a=await currentAccount();
 if(!a)return <main className="auth"><div className="auth-brand"><img src="/scolia.svg" alt="" width="68" height="68"/><h1>SCOLIA Pro</h1><p>Gestion scolaire centralisée</p><p>Un espace de travail sécurisé pour votre établissement.</p></div><section><h1>Connexion</h1><p>Connectez-vous à votre établissement.</p><Form action="login" label="Se connecter" done="/" fields={[{name:'slug',label:'Identifiant de l’établissement'},{name:'email',label:'Adresse e-mail',type:'email'},{name:'password',label:'Mot de passe',type:'password'}]}/><Link href="/activation">Activer un compte invité</Link></section></main>;
 const allowed=['admin','secretary'].includes(a.role);
 const filters=await searchParams;const page=Math.min(100000,Math.max(1,parseInt(filters.page??'1',10)||1));
 const accounts=a.role==='admin'?(await db().query('SELECT id,name,email,role,active FROM accounts WHERE institution_id=$1 ORDER BY name,email',[a.institution_id])).rows:[];
 return <div className="workspace"><main id="accueil"><h1>Tableau de bord</h1><p>{a.name} · {roleNames[a.role]}</p><Dashboard account={a}/>{allowed&&<Catalog institutionId={a.institution_id}/>} {allowed&&<Learners institutionId={a.institution_id} page={page} promotion={typeof filters.promotion==='string'?filters.promotion:''} status={typeof filters.status==='string'?filters.status:''}/>}{a.role==='admin'&&<section id="comptes"><h2>Utilisateurs de l’établissement</h2><div className="table-scroll"><table><thead><tr><th>Nom</th><th>Adresse e-mail</th><th>Rôle</th><th>Statut</th><th>Action</th></tr></thead><tbody>{accounts.map(u=><tr key={u.id}><td>{u.name}</td><td>{u.email}</td><td>{roleNames[u.role]}</td><td>{u.active?'Actif':'Suspendu'}</td><td>{u.role==='admin'?'Compte protégé':<Form action="account-status" label={u.active?'Suspendre':'Réactiver'} fields={[]} hidden={{id:u.id,status:u.active?'suspended':'active'}}/>}</td></tr>)}</tbody></table></div><h2>Inviter un utilisateur</h2><Form action="invite" label="Générer une invitation" fields={[{name:'email',label:'Adresse e-mail',type:'email'},{name:'role',label:'Rôle',options:Object.entries(roleNames)}]}/></section>}</main></div>;
}
