import {redirect} from 'next/navigation';
import {currentAccount} from '../../lib/auth';
import {SetupWizard} from './wizard';
export const dynamic='force-dynamic';
export default async function Configuration(){
 if(await currentAccount())redirect('/parametres');
 return <SetupWizard/>;
}
