import {redirect} from 'next/navigation';
import {currentAccount} from '../../lib/auth';
import {SetupWizard} from './wizard';
import {platformEnabled,platformReady} from '../../lib/platform-state';
export const dynamic='force-dynamic';
export default async function Configuration(){
 if(await currentAccount())redirect('/parametres');
 if(!await platformReady())redirect('/');
 return <SetupWizard selfService={platformEnabled()}/>;
}
