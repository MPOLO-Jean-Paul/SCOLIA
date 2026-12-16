import {redirect,notFound} from 'next/navigation';
import {currentAccount} from '../../lib/auth';
import {Catalog} from '../catalog';
import {CardProfile} from './card-profile';
import {db} from '../../lib/db';
export const dynamic='force-dynamic';
export default async function SettingsPage(){const a=await currentAccount();if(!a)redirect('/');if(!['admin','secretary'].includes(a.role))notFound();const {rows:[profile]}=a.role==='admin'?await db().query('SELECT institute,ministry,direction,division,address,city_zone,country,email,website FROM school_card_profiles WHERE institution_id=$1',[a.institution_id]):{rows:[]};return <div className="workspace"><main className="settings-workspace"><div className="workspace-page-heading"><div><h1>Paramètres</h1><p>Identité de l’établissement, année scolaire, promotions et tarifs.</p></div></div><Catalog institutionId={a.institution_id}/>{a.role==='admin'&&<CardProfile profile={profile??{}} configured={!!profile}/>}</main></div>;}
