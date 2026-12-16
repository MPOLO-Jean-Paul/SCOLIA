import Link from 'next/link';
import {QrScanner} from './scanner';
import {redirect,notFound} from 'next/navigation';
import {currentAccount} from '../../lib/auth';
import {db} from '../../lib/db';
import {ShieldCheck,ShieldAlert} from '../access-icons';
import {money} from '../../lib/money-display';
export const dynamic='force-dynamic';
export default async function Verify({searchParams}:{searchParams:Promise<{code?:string}>}){
 const a=await currentAccount();if(!a)redirect('/');if(!['admin','secretary','accountant','teacher'].includes(a.role))notFound();
 const q=await searchParams,input=typeof q.code==='string'?q.code.trim().toUpperCase():'',i=a.institution_id;
 let result:any=null,kind='';
 if(/^SCOLIA-EXAM:[A-F0-9]{32}$/.test(input)&&['admin','secretary','teacher'].includes(a.role)){
 kind='exam';const {rows:[r]}=await db().query("SELECT c.snapshot->>'anonymous_code' AS code,c.snapshot->>'session' AS session,c.snapshot->>'promotion' AS promotion,c.revoked_at,e.status,(now() AT TIME ZONE 'Africa/Lubumbashi')::date BETWEEN s.starts_on AND s.ends_on AS in_period FROM exam_cards c JOIN enrollments e ON e.institution_id=c.institution_id AND e.id=c.enrollment_id JOIN exam_sessions s ON s.institution_id=c.institution_id AND s.id=c.session_id WHERE c.institution_id=$1 AND c.code=$2",[i,input.slice(12)]);result=r;
 }else if(/^SCOLIA-RECU:[A-Z0-9]{10}$/.test(input)&&['admin','secretary','accountant'].includes(a.role)){
 kind='receipt';const {rows:[r]}=await db().query("SELECT number,status,amount,snapshot->>'symbol' AS symbol,payment_date::text FROM receipts WHERE institution_id=$1 AND verification_code=$2",[i,input.slice(12)]);result=r;
 }
 return <div className="workspace"><main className="verification-workspace"><Link className="web-back-link" href="/">Accueil</Link><div className="workspace-page-heading"><div><h1>Vérification des documents</h1><p>Contrôle en ligne des références SCOLIA.</p></div></div><div className="context-guide"><strong>Vérifier un document</strong><p>Scannez le QR Code ou saisissez sa référence. {a.role==='teacher'?'Cartes d’examens uniquement.':a.role==='accountant'?'Reçus uniquement.':'Cartes d’examens et reçus.'} Le contrôle est limité à votre établissement.</p></div><section className="verification-methods"><h2>Choisir une méthode</h2><QrScanner/><details className="guided-disclosure" open={!input}><summary>Saisie manuelle du code</summary><form method="get"><label>Référence QR<input name="code" maxLength={80} defaultValue={input} autoCapitalize="characters" autoComplete="off" spellCheck={false} required/></label><button>Vérifier</button></form></details></section>{input&&<section className="verification-result" aria-label="Résultat du contrôle"><h2 className="work-heading">{result&&(kind==='receipt'?result.status==='Valide':!result.revoked_at&&result.status==='Actif'&&result.in_period)?<ShieldCheck size={25}/>:<ShieldAlert size={25}/>}Résultat du contrôle</h2>{!result?<p>Document introuvable ou accès non autorisé.</p>:kind==='exam'?<><h2>{result.revoked_at||result.status!=='Actif'?'Carte non valide':result.in_period?'Carte valide pour la session':'Carte émise — hors dates de session'}</h2><dl className="identity-details">{[['Code anonyme',result.code],['Promotion',result.promotion],['Session',result.session]].map(([label,value])=><div key={label}><dt>{label}</dt><dd>{value??'—'}</dd></div>)}</dl></>:<><h2>{result.status==='Valide'?'Reçu valide':'Reçu annulé'}</h2><dl className="identity-details">{[['Numéro',result.number],['Montant',money(result.amount,result.symbol)],['Date',result.payment_date]].map(([label,value])=><div key={label}><dt>{label}</dt><dd>{value??'—'}</dd></div>)}</dl></>}<Link href="/verification">Vérifier un autre document</Link></section>}</main></div>;
}
