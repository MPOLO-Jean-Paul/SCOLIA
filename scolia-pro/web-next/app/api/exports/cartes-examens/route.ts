import {currentAccount} from '../../../../lib/auth';
import {db} from '../../../../lib/db';
import {examCardsPdf,download} from '../../../../lib/exports';
export const runtime='nodejs';
export const dynamic='force-dynamic';
export async function GET(req:Request){
 const a=await currentAccount();if(!a)return new Response('Connexion requise',{status:401});if(!['admin','secretary'].includes(a.role))return new Response('Accès refusé',{status:403});
 const session=new URL(req.url).searchParams.get('session')??'';
 const {rows}=await db().query("SELECT c.code,c.snapshot FROM exam_cards c JOIN enrollments e ON e.institution_id=c.institution_id AND e.id=c.enrollment_id WHERE c.institution_id=$1 AND c.session_id::text=$2 AND c.revoked_at IS NULL AND e.status='Actif' ORDER BY c.snapshot->>'promotion',c.snapshot->>'nom',c.snapshot->>'postnom',c.snapshot->>'prenom',c.id LIMIT 1001",[a.institution_id,session]);
 if(!rows.length)return new Response('Aucune carte valide pour cette session',{status:404});if(rows.length>1000)return new Response('Export limité à 1000 cartes',{status:413});
 try{return download(await examCardsPdf(rows),'cartes-examens.pdf','application/pdf');}catch(e){console.error('exam export failed',e instanceof Error?e.name:'unknown');return new Response('Impossible de générer les cartes. Vérifiez les identités.',{status:422});}
}
