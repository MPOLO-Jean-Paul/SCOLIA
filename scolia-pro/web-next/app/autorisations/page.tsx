import {currentAccount} from '../../lib/auth';
import {redirect} from 'next/navigation';
import {DevicePermissions} from './permissions';
import {ReleasePanel} from '../release-control';
export default async function Permissions(){if(!await currentAccount())redirect('/');return <div className="workspace"><main><h1>Autorisations de l’application</h1><DevicePermissions/><ReleasePanel/></main></div>;}
