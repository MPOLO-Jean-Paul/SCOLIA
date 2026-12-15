import type {Metadata} from 'next';
import './style.css';
import {RegisterWorker} from './register-worker';
export const metadata:Metadata={title:'SCOLIA Pro Web',description:'Gestion scolaire centralisée',icons:{icon:'/scolia.png'}};
export default function Layout({children}:{children:React.ReactNode}){return <html lang="fr"><body>{children}<RegisterWorker/></body></html>;}
