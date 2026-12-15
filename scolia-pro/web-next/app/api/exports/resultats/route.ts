import {currentAccount} from '../../../../lib/auth';
import {academicDocument} from '../../../../lib/academic-documents';
import {academicPdf,download} from '../../../../lib/exports';
export const runtime='nodejs';export const dynamic='force-dynamic';
const uuid=(s:string)=>/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(s);
export async function GET(req:Request){
 const a=await currentAccount();if(!a)return new Response('Connexion requise',{status:401});
 if(!['admin','secretary'].includes(a.role))return new Response('Accès refusé',{status:403});
 const q=new URL(req.url).searchParams,p=q.get('promotion')??'',period=q.get('period')??'Annuel',en=q.get('enrollment')??'';
 if(!uuid(p)||!['S1','S2','Annuel'].includes(period)||(en&&!uuid(en)))return new Response('Filtre invalide',{status:400});
 const data=await academicDocument(a,p,period,en||undefined);if(!data)return new Response('Résultats clôturés introuvables',{status:404});
 if(data.rows.length>2000)return new Response('Export limité à 2000 résultats',{status:413});
 try{return download(await academicPdf(data,!!en),(en?'bulletin-':'pv-')+data.promo.code.replace(/[^A-Z0-9]/gi,'')+'-'+period+'.pdf','application/pdf');}
 catch(e){console.error('academic export failed',e instanceof Error?e.name:'unknown');return new Response('Impossible de générer ce document.',{status:422});}
}
