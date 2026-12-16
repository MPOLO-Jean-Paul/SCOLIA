'use client';
import {createContext,useContext,useEffect,useRef,useState,type ReactNode} from 'react';
import {Download,NativeDownload} from './access-icons';
type InstallEvent=Event&{prompt:()=>Promise<unknown>;userChoice:Promise<{outcome:'accepted'|'dismissed'}>};
type Platform='android-edge'|'android-chrome'|'android-other'|'ios'|'desktop';
function platform():Platform{
 const ua=navigator.userAgent;
 if(/Android/i.test(ua)){if(/EdgA\//i.test(ua))return 'android-edge';if(/Chrome\//i.test(ua)&&!/(SamsungBrowser|OPR\/|Firefox\/|; wv\))/i.test(ua))return 'android-chrome';return 'android-other';}
 if(/iPhone|iPad|iPod/i.test(ua)||(/Macintosh/i.test(ua)&&navigator.maxTouchPoints>1))return 'ios';
 return 'desktop';
}
type PwaState={available:boolean;installed:boolean;accepted:boolean;platform:Platform;worker:'checking'|'ready'|'unavailable';install:()=>Promise<void>};
const Pwa=createContext<PwaState>({available:false,installed:false,accepted:false,platform:'desktop',worker:'checking',install:async()=>{}});
export function PwaProvider({children}:{children:ReactNode}){
 const deferred=useRef<InstallEvent|null>(null),[available,setAvailable]=useState(false),[installed,setInstalled]=useState(false),[accepted,setAccepted]=useState(false),[device,setDevice]=useState<Platform>('desktop'),[worker,setWorker]=useState<PwaState['worker']>('checking');
 useEffect(()=>{
  let active=true;
  const modes=['standalone','fullscreen','window-controls-overlay'].map(mode=>window.matchMedia('(display-mode: '+mode+')'));
  const update=()=>{const value=modes.some(m=>m.matches)||(navigator as Navigator&{standalone?:boolean}).standalone===true;setInstalled(value);document.documentElement.dataset.installed=value?'yes':'no';};
  const capture=(e:Event)=>{e.preventDefault();deferred.current=e as InstallEvent;setAvailable(true);};
  const complete=()=>{deferred.current=null;setAvailable(false);setAccepted(true);update();};
  setDevice(platform());update();modes.forEach(m=>m.addEventListener('change',update));window.addEventListener('beforeinstallprompt',capture);window.addEventListener('appinstalled',complete);
  if('serviceWorker' in navigator)navigator.serviceWorker.register('/sw.js',{scope:'/',updateViaCache:'none'}).then(()=>navigator.serviceWorker.ready).then(()=>{if(active)setWorker('ready');}).catch(()=>{if(active)setWorker('unavailable');});
  else setWorker('unavailable');
  return()=>{active=false;modes.forEach(m=>m.removeEventListener('change',update));window.removeEventListener('beforeinstallprompt',capture);window.removeEventListener('appinstalled',complete);};
 },[]);
 async function install(){
  const event=deferred.current;if(!event)return;
  deferred.current=null;setAvailable(false);
  await event.prompt();const choice=await event.userChoice;
  if(choice.outcome==='accepted')setAccepted(true);
 }
 return <Pwa.Provider value={{available,installed,accepted,platform:device,worker,install}}>{children}</Pwa.Provider>;
}
export function InstallControl({native=false}:{native?:boolean}={}){
 const Icon=native?NativeDownload:Download;
 const p=useContext(Pwa),dialog=useRef<HTMLDialogElement>(null),[busy,setBusy]=useState(false),[copied,setCopied]=useState(false);
 if(p.installed)return null;
 const android=p.platform.startsWith('android'),useChrome=android&&p.platform!=='android-chrome';
 async function click(){
  if(!p.available||useChrome||p.accepted){dialog.current?.showModal();return;}
  setBusy(true);try{await p.install();}catch{dialog.current?.showModal();}finally{setBusy(false);}
 }
 return <><button type="button" className="shell-icon" aria-label="Installer SCOLIA" title="Installer SCOLIA" disabled={busy} onClick={click}><Icon size={19}/></button><dialog ref={dialog} className="install-dialog pwa-install-dialog" aria-label="Installation de SCOLIA"><div className="dialog-heading"><strong>Installer SCOLIA Pro</strong><button type="button" className="shell-icon" aria-label="Fermer l’installation" onClick={()=>dialog.current?.close()}>×</button></div><div className="install-guide">
 <div className="pwa-install-heading"><img src="/scolia.svg" alt="" width="44" height="44"/><div><strong>Application autonome</strong><p>Sans barre d’adresse ni commandes du navigateur, lorsque l’appareil le permet.</p></div></div>
 {p.accepted?<p role="status">Installation acceptée. Ouvrez SCOLIA depuis son icône sur l’écran d’accueil pour vérifier le mode autonome.</p>:android?<><p>{useChrome?'Ce navigateur Android peut créer un simple raccourci avec son propre badge. Pour privilégier une véritable installation, ouvrez SCOLIA dans Google Chrome.':'Dans Google Chrome, ouvrez le menu ⋮ puis « Installer l’application ». Si deux choix apparaissent, choisissez Installer, et non Créer un raccourci.'}</p>{useChrome&&<><p>Adresse à ouvrir dans Chrome :</p><code className="pwa-install-url">{typeof window!=='undefined'?window.location.origin:'https://scolia.jp-services.org'}</code><button type="button" onClick={async()=>{try{await navigator.clipboard.writeText(window.location.origin);setCopied(true);}catch{setCopied(false);}}}>Copier l’adresse</button>{copied&&<p role="status">Adresse copiée.</p>}</>}<p>Sur les appareils compatibles, Chrome crée une application Android autonome (WebAPK). Si seul un raccourci est proposé, le navigateur ou l’appareil ne permet pas cette installation pour le moment.</p></>:p.platform==='ios'?<p>Ouvrez SCOLIA dans Safari, choisissez Partager, puis Sur l’écran d’accueil et activez l’ouverture comme app Web si l’option est proposée.</p>:<p>Sur ordinateur, utilisez la commande Installer SCOLIA dans Chrome ou Edge pour ouvrir l’application dans sa propre fenêtre.</p>}
 {p.worker==='unavailable'&&<p role="status">Le service d’installation n’a pas pu être initialisé. Actualisez la page et vérifiez votre connexion.</p>}
 <p className="pwa-install-note">Internet reste nécessaire pour accéder aux données centralisées. La barre d’état d’Android ou d’iOS reste gérée par le système.</p>
 </div></dialog></>;
}
