import {currentAccount} from '../../../../lib/auth';
import {tx} from '../../../../lib/db';
import {download} from '../../../../lib/exports';
import {nativeCardPdf} from '../../../../lib/native-card-pdf';
export const runtime='nodejs';
export const dynamic='force-dynamic';
export async function GET(req:Request){
 const a=await currentAccount();if(!a)return new Response('Connexion requise',{status:401});if(!['admin','secretary'].includes(a.role))return new Response('Accès refusé',{status:403});
 const q=new URL(req.url).searchParams,session=q.get('session')??'',copies=Number(q.get('copies')??1),promotion=q.get('promotion')??'';
 if(!Number.isInteger(copies)||copies<1||copies>5)return new Response('Nombre d’exemplaires invalide',{status:400});
 const data=await tx(async c=>{await c.query('SET TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY');
 const {rows}=await c.query("SELECT c.code,c.snapshot,e.promotion_id FROM exam_cards c JOIN enrollments e ON e.institution_id=c.institution_id AND e.id=c.enrollment_id WHERE c.institution_id=$1 AND c.session_id::text=$2 AND c.revoked_at IS NULL AND e.status='Actif' AND ($3='' OR e.promotion_id::text=$3) ORDER BY c.snapshot->>'promotion',c.snapshot->>'nom',c.snapshot->>'postnom',c.snapshot->>'prenom',c.id LIMIT 1001",[a.institution_id,session,promotion]);
 if(!rows.length)return null;
 const {rows:[header]}=await c.query('SELECT p.*,i.name,i.phone,i.address AS school_address,i.city FROM school_card_profiles p JOIN institutions i ON i.id=p.institution_id WHERE p.institution_id=$1',[a.institution_id]);
 const {rows:promotions}=await c.query('SELECT p.id FROM promotions p JOIN exam_sessions s ON s.institution_id=p.institution_id AND s.year_id=p.year_id WHERE s.institution_id=$1 AND s.id::text=$2',[a.institution_id,session]);
 return {rows,header,ids:promotions.map(p=>p.id)};});
 if(!data)return new Response('Aucune carte valide pour cette session',{status:404});if(!data.header)return new Response('Le logo officiel de votre établissement est requis. Configurez le profil des cartes.',{status:409});if(data.rows.length*copies>1000)return new Response('Export limité à 1000 cartes',{status:413});
 try{return download(await nativeCardPdf(data.rows,data.header,data.ids,copies),'cartes-examens.pdf','application/pdf');}catch(e){console.error('native card export failed',e instanceof Error?e.name:'unknown');return new Response('Impossible de générer les cartes. Vérifiez le profil et les identités.',{status:422});}
}
