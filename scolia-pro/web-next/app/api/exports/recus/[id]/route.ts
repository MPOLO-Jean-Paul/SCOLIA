import {currentAccount} from '../../../../../lib/auth';
import {db} from '../../../../../lib/db';
import {financeRoles} from '../../../../../lib/finance';
import {receiptPdf,download} from '../../../../../lib/exports';
export const runtime='nodejs';
export const dynamic='force-dynamic';
export async function GET(_req:Request,{params}:{params:Promise<{id:string}>}){
 const a=await currentAccount();if(!a)return new Response('Connexion requise',{status:401});
 if(!financeRoles.includes(a.role))return new Response('Accès refusé',{status:403});
 const {id}=await params;
 const {rows:[r]}=await db().query('SELECT number,payment_date::text,amount,method,status,snapshot,verification_code,cancellation_reason FROM receipts WHERE institution_id=$1 AND id::text=$2',[a.institution_id,id]);
 if(!r)return new Response('Reçu introuvable',{status:404});
 try{return download(await receiptPdf(r),'recu-'+r.number.replace(/[^A-Za-z0-9-]/g,'')+'.pdf','application/pdf');}
 catch(e){console.error('receipt export failed',e instanceof Error?e.name:'unknown');return new Response('Impossible de générer le reçu PDF.',{status:422});}
}
