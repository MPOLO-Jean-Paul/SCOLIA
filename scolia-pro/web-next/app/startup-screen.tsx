'use client';
import {useEffect,useState} from 'react';
import {usePathname} from 'next/navigation';
/** Initial document hydration only. No artificial wait, no overlay on route transitions. */
export function StartupScreen(){
 const path=usePathname(),[ready,setReady]=useState(false);
 useEffect(()=>{const frame=requestAnimationFrame(()=>setReady(true));return()=>cancelAnimationFrame(frame);},[]);
 if(ready||path!=='/')return null;
 return <div className="startup-screen" role="status" aria-label="Démarrage de SCOLIA Pro">
  <div className="startup-content"><div className="startup-logo"><img src="/scolia.svg" width="62" height="62" alt=""/></div>
  <p className="startup-title">SCOLIA Pro</p>
  <div className="startup-dots" aria-hidden="true"><span className="startup-dot"/><span className="startup-dot"/><span className="startup-dot"/></div>
  <div className="startup-retry"><p>Le chargement prend plus de temps que prévu.</p><a href="/">Réessayer</a></div>
  </div>
 </div>;
}
