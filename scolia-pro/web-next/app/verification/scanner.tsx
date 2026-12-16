'use client';
import {useEffect,useRef,useState} from 'react';
import {useRouter} from 'next/navigation';
import {ScanLine} from '../access-icons';
type Detector={detect:(source:HTMLVideoElement)=>Promise<{rawValue:string}[]>};
export function QrScanner(){
 const video=useRef<HTMLVideoElement>(null),stream=useRef<MediaStream|null>(null),timer=useRef<ReturnType<typeof setTimeout>|null>(null),generation=useRef(0),[active,setActive]=useState(false),[msg,setMsg]=useState(''),router=useRouter();
 function stop(){generation.current++;if(timer.current)clearTimeout(timer.current);stream.current?.getTracks().forEach(t=>t.stop());stream.current=null;if(video.current)video.current.srcObject=null;}
 useEffect(()=>{const hide=()=>{if(document.visibilityState==='hidden'){stop();setActive(false);}};document.addEventListener('visibilitychange',hide);return()=>{document.removeEventListener('visibilitychange',hide);stop();};},[]);
 async function start(){
 const Barcode=(window as unknown as {BarcodeDetector?:new(o:{formats:string[]})=>Detector}).BarcodeDetector;
 if(!Barcode||!navigator.mediaDevices?.getUserMedia){setMsg('Scanner non pris en charge : utilisez le lecteur QR du téléphone et collez le code.');return;}
 stop();const id=generation.current;setActive(true);setMsg('');
 try{const media=await navigator.mediaDevices.getUserMedia({video:{facingMode:{ideal:'environment'}},audio:false});if(id!==generation.current){media.getTracks().forEach(t=>t.stop());return;}stream.current=media;
 const el=video.current;if(!el)throw Error();el.srcObject=media;await el.play();const detector=new Barcode({formats:['qr_code']});
 const scan=async()=>{if(id!==generation.current)return;try{const codes=await detector.detect(el);if(id!==generation.current)return;const code=codes.map(c=>c.rawValue.trim().toUpperCase()).find(c=>/^SCOLIA-(EXAM:[A-F0-9]{32}|RECU:[A-Z0-9]{10})$/.test(c));if(code){stop();setActive(false);router.push('/verification?code='+encodeURIComponent(code));return;}}catch{}if(id===generation.current)timer.current=setTimeout(scan,180);};void scan();
 }catch{if(id===generation.current){stop();setActive(false);setMsg('Caméra indisponible ou refusée. La saisie manuelle reste possible.');}}
 }
 return <div className="qr-scanner"><div className="scanner-description"><ScanLine size={24} aria-hidden="true"/><div><strong>Utiliser la caméra</strong><p>Placez le QR Code dans le champ de la caméra. Aucun enregistrement vidéo.</p></div></div><button type="button" onClick={active?()=>{stop();setActive(false);}:start}>{active?'Fermer la caméra':'Scanner un QR Code'}</button><video ref={video} muted playsInline hidden={!active} aria-label="Aperçu du scanner QR"/><p role="status">{msg}</p></div>;
}
