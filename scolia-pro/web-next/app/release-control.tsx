'use client';
import {createContext,useContext,useEffect,useRef,useState,useCallback,type ReactNode} from 'react';
import {RefreshCw,Wifi,Download} from './access-icons';
type State='unknown'|'checking'|'current'|'available'|'unavailable';
type ReleaseContext={release:string;state:State;check:()=>Promise<void>};
const Context=createContext<ReleaseContext>({release:'',state:'unknown',check:async()=>{}});
export function ReleaseProvider({release,children}:{release:string;children:ReactNode}){
 const [state,setState]=useState<State>('unknown'),pending=useRef(false),last=useRef(0);
 const check=useCallback(async()=>{
 if(pending.current)return;pending.current=true;last.current=Date.now();setState('checking');
 try{
 const r=await fetch('/api/version',{cache:'no-store',signal:AbortSignal.timeout(8000)});
 if(!r.ok)throw Error();
 const d=await r.json();
 if(typeof d.release!=='string'||!/^([a-f0-9]{16}|development)$/.test(d.release))throw Error();
 setState(d.release===release?'current':'available');
 }catch{setState('unavailable');}finally{pending.current=false;}
 },[release]);
 useEffect(()=>{
 const resume=()=>{if(document.visibilityState==='visible'&&navigator.onLine&&Date.now()-last.current>=60000)void check();};
 const reconnect=()=>{if(document.visibilityState==='visible')void check();};
 resume();window.addEventListener('online',reconnect);window.addEventListener('focus',resume);document.addEventListener('visibilitychange',resume);
 return()=>{window.removeEventListener('online',reconnect);window.removeEventListener('focus',resume);document.removeEventListener('visibilitychange',resume);};
 },[check]);
 return <Context.Provider value={{release,state,check}}>{children}</Context.Provider>;
}
export function UpdateNotice(){
 const {state}=useContext(Context);
 return state==='available'?<a className="release-notice" href="/autorisations#version" title="Nouvelle version disponible"><Download size={16} aria-hidden="true"/><span>Mise à jour</span></a>:null;
}
export function ReleasePanel(){
 const {release,state,check}=useContext(Context),dialog=useRef<HTMLDialogElement>(null),[confirmed,setConfirmed]=useState(false),[health,setHealth]=useState('Non vérifié'),[busy,setBusy]=useState(false);
 const status:Record<State,string>={unknown:'Non vérifiée',checking:'Vérification…',current:'Version à jour',available:'Nouvelle version disponible',unavailable:'Vérification indisponible'};
 async function server(){
 setBusy(true);setHealth('Vérification…');
 try{const r=await fetch('/api/health',{cache:'no-store',signal:AbortSignal.timeout(8000)});const data=await r.json();setHealth(r.ok&&data.status==='ok'?'Serveur et base de données disponibles':'Service temporairement indisponible');}catch{setHealth('Serveur inaccessible');}finally{setBusy(false);}
 }
 return <section id="version" aria-label="Version et connexion"><h2>Application et mises à jour</h2><p>Version de cette compilation : <code>{release}</code></p><p role="status" data-testid="release-state">{status[state]}</p><div className="release-actions"><button type="button" disabled={state==='checking'} onClick={()=>void check()}><RefreshCw size={17} aria-hidden="true"/> Rechercher une mise à jour</button>{state==='available'&&<button type="button" onClick={()=>{setConfirmed(false);dialog.current?.showModal();}}>Installer la mise à jour</button>}</div><p>La version est vérifiée au retour dans l’application. Aucun rechargement automatique pendant une opération.</p><h3>Connexion au serveur central</h3><p role="status">{health}</p><button type="button" disabled={busy} className="release-health" onClick={server}><Wifi size={17} aria-hidden="true"/> Tester la connexion</button><dialog ref={dialog} className="install-dialog" aria-label="Confirmer la mise à jour"><div className="dialog-heading"><strong>Actualiser SCOLIA</strong><button className="shell-icon" type="button" aria-label="Fermer" onClick={()=>dialog.current?.close()}>×</button></div><div className="install-guide"><p>Une actualisation ferme les formulaires ouverts. Terminez ou annulez les opérations en cours et vérifiez le journal si un paiement est incertain.</p><label><input type="checkbox" checked={confirmed} onChange={e=>setConfirmed(e.target.checked)}/> J’ai terminé mes opérations en cours.</label><div className="release-actions"><button type="button" onClick={()=>dialog.current?.close()}>Plus tard</button><button type="button" disabled={!confirmed} onClick={()=>window.location.reload()}>Actualiser maintenant</button></div></div></dialog></section>;
}
