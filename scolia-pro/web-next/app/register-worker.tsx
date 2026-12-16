'use client';
import {createContext,useContext,useEffect,useRef,useState,type ReactNode} from 'react';
import {Download} from './access-icons';
import {NativeDownload} from './access-icons';
type InstallEvent=Event&{prompt:()=>Promise<unknown>;userChoice:Promise<{outcome:'accepted'|'dismissed'}>};
const Pwa=createContext<{available:boolean;installed:boolean;install:()=>Promise<void>}>({available:false,installed:false,install:async()=>{}});
export function PwaProvider({children}:{children:ReactNode}){
 const deferred=useRef<InstallEvent|null>(null),[available,setAvailable]=useState(false),[installed,setInstalled]=useState(false);
 useEffect(()=>{
 const mode=window.matchMedia('(display-mode: standalone)'),update=()=>{const value=mode.matches||(navigator as Navigator&{standalone?:boolean}).standalone===true;setInstalled(value);document.documentElement.dataset.installed=value?'yes':'no';};
 const capture=(e:Event)=>{e.preventDefault();deferred.current=e as InstallEvent;setAvailable(true);};
 const complete=()=>{deferred.current=null;setAvailable(false);update();};
 update();mode.addEventListener('change',update);window.addEventListener('beforeinstallprompt',capture);window.addEventListener('appinstalled',complete);
 if('serviceWorker' in navigator)navigator.serviceWorker.register('/sw.js',{updateViaCache:'none'}).catch(()=>{});
 return()=>{mode.removeEventListener('change',update);window.removeEventListener('beforeinstallprompt',capture);window.removeEventListener('appinstalled',complete);};
 },[]);
 async function install(){const event=deferred.current;if(!event)return;deferred.current=null;setAvailable(false);await event.prompt();await event.userChoice;}
 return <Pwa.Provider value={{available,installed,install}}>{children}</Pwa.Provider>;
}
export function InstallControl({native=false}:{native?:boolean}={}){const Icon=native?NativeDownload:Download;
 const p=useContext(Pwa),dialog=useRef<HTMLDialogElement>(null),[busy,setBusy]=useState(false);
 if(p.installed)return null;
 async function click(){if(!p.available){dialog.current?.showModal();return;}setBusy(true);try{await p.install();}catch{dialog.current?.showModal();}finally{setBusy(false);}}
 return <><button type="button" className="shell-icon" aria-label="Installer SCOLIA" title="Installer SCOLIA" disabled={busy} onClick={click}><Icon size={19}/></button><dialog ref={dialog} className="install-dialog" aria-label="Installation de SCOLIA"><div className="dialog-heading"><strong>Installer SCOLIA Pro</strong><button type="button" className="shell-icon" aria-label="Fermer l’installation" onClick={()=>dialog.current?.close()}>×</button></div><div className="install-guide"><p>Android : menu de Chrome, Installer l’application ou Ajouter à l’écran d’accueil.</p><p>Windows : utilisez la commande d’installation de Chrome ou Edge.</p><p>iPhone : Partager, puis Sur l’écran d’accueil.</p><p>Internet reste nécessaire pour accéder aux données centralisées.</p></div></dialog></>;
}
