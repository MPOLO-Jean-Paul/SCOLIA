import type {Metadata,Viewport} from 'next';
import '@fontsource-variable/google-sans-flex';
import './style.css';
import './native-theme.css';
import './web-workspace.css';
import './access-native.css';
import {StartupScreen} from './startup-screen';
import {PwaProvider} from './register-worker';
import {ReleaseProvider} from './release-control';
import {releaseId} from '../lib/release';
import {currentAccount} from '../lib/auth';
import {AppShell} from './shell';
export const viewport:Viewport={width:'device-width',initialScale:1,viewportFit:'cover',interactiveWidget:'resizes-content',themeColor:[{media:'(prefers-color-scheme: light)',color:'#f8fafd'},{media:'(prefers-color-scheme: dark)',color:'#131314'}]};
export const metadata:Metadata={title:'SCOLIA Pro Web',description:'Gestion scolaire centralisée',icons:{icon:'/scolia.png',apple:'/scolia.png'},appleWebApp:{capable:true,title:'SCOLIA Pro',statusBarStyle:'default'}};
export default async function Layout({children}:{children:React.ReactNode}){
 const a=await currentAccount();
 const user=a?{name:a.name,role:a.role,institution:a.institution_name,kind:a.institution_kind??''}:null;
 return <html lang="fr" suppressHydrationWarning><body><StartupScreen/><PwaProvider><ReleaseProvider release={releaseId}><AppShell user={user}>{children}</AppShell></ReleaseProvider></PwaProvider></body></html>;
}
