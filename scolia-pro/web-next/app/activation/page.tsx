import Link from 'next/link';
import {Form} from '../forms';
import {AccessFrame} from '../access-frame';
export default function Activation(){return <AccessFrame title="Activer mon compte" description="Utilisez le code à usage unique de votre établissement."><Form action="activate" label="Activer" done="/" fields={[{name:'code',label:'Code d’invitation'},{name:'name',label:'Nom complet'},{name:'password',label:'Mot de passe (12 caractères minimum)',type:'password'}]}/><Link href="/">Retour à la connexion</Link></AccessFrame>;}
