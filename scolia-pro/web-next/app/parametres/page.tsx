import {redirect,notFound} from 'next/navigation';
import {currentAccount} from '../../lib/auth';
import {Catalog} from '../catalog';
export const dynamic='force-dynamic';
export default async function SettingsPage(){const a=await currentAccount();if(!a)redirect('/');if(!['admin','secretary'].includes(a.role))notFound();return <div className="workspace"><main><h1>Paramètres</h1><Catalog institutionId={a.institution_id}/></main></div>;}
