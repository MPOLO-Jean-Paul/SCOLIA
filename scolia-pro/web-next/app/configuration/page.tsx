import Link from 'next/link';
import {redirect} from 'next/navigation';
import {currentAccount} from '../../lib/auth';
import {AccessFrame} from '../access-frame';
import {Form} from '../forms';
export const dynamic='force-dynamic';
export default async function Configuration(){
 if(await currentAccount())redirect('/parametres');
 return <AccessFrame title="Configuration" description="Créez votre établissement et son premier compte administrateur.">
 <p className="setup-explainer">Munissez-vous d’un code de configuration délivré par JP Services. Il ne donne aucun accès à un établissement existant.</p>
 <Form action="institution-setup" label="Créer mon établissement" done="/?configured=1" fields={[
 {name:'setup_code',label:'Code de configuration',placeholder:'Code à usage unique'},
 {name:'slug',label:'Identifiant de l’établissement',placeholder:'Ex. mon-ecole'},
 {name:'institution_name',label:'Nom de l’établissement',placeholder:'Nom officiel'},
 {name:'kind',label:'Type d’établissement',options:[['ITM','ITM — Institut technique médical'],['IEM','IEM — Institut d’enseignement médical'],['EPST','EPST — Établissement scolaire'],['ESU','ESU — Enseignement supérieur']]},
 {name:'name',label:'Nom complet de l’administrateur',placeholder:'Votre nom complet'},
 {name:'email',label:'Adresse e-mail',type:'email'},
 {name:'password',label:'Mot de passe',type:'password',placeholder:'12 caractères minimum'},
 {name:'confirm_password',label:'Confirmer le mot de passe',type:'password',placeholder:'Saisissez à nouveau le mot de passe'}
 ]}/>
 <div className="setup-options"><Link href="/">Retour à la connexion</Link><Link href="/activation">J’ai reçu une invitation à un compte</Link></div>
 </AccessFrame>;
}
