import Link from 'next/link';
import {Form} from '../forms';
export default function Activation(){return <main className="auth"><section><h1>Activer mon compte</h1><p>Utilisez le code à usage unique de votre établissement.</p><Form action="activate" label="Activer" done="/" fields={[{name:'code',label:'Code d’invitation'},{name:'name',label:'Nom complet'},{name:'password',label:'Mot de passe (12 caractères minimum)',type:'password'}]}/><Link href="/">Retour à la connexion</Link></section></main>;}
