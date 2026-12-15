import {currentAccount} from '../../lib/auth';
import {redirect} from 'next/navigation';
import {DevicePermissions} from './permissions';
export default async function Permissions(){if(!await currentAccount())redirect('/');return <div className="workspace"><main><h1>Autorisations de l’application</h1><DevicePermissions/></main></div>;}
