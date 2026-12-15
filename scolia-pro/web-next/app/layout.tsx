import type {Metadata} from 'next';
import '@fontsource-variable/google-sans-flex';
import './style.css';
import {RegisterWorker} from './register-worker';
import {currentAccount} from '../lib/auth';
import {db} from '../lib/db';
import {AppShell} from './shell';
export const metadata:Metadata={title:'SCOLIA Pro Web',description:'Gestion scolaire centralisée',icons:{icon:'/scolia.png'}};
export default async function Layout({children}:{children:React.ReactNode}){
 const a=await currentAccount();
 const school=a?(await db().query('SELECT kind FROM institutions WHERE id=$1',[a.institution_id])).rows[0]:null;
 const user=a?{name:a.name,role:a.role,institution:a.institution_name,kind:school?.kind??''}:null;
 return <html lang="fr" suppressHydrationWarning><body><AppShell user={user}>{children}</AppShell><RegisterWorker/></body></html>;
}
