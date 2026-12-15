import {currentAccount} from '../../../../lib/auth';
import {tx} from '../../../../lib/db';
import {rosterPdf,rosterExcel,download,type RosterRow} from '../../../../lib/exports';
export const runtime='nodejs';
export const dynamic='force-dynamic';
export async function GET(req:Request){
 const a=await currentAccount();if(!a)return new Response('Connexion requise',{status:401});
 if(!['admin','secretary'].includes(a.role))return new Response('Accès refusé',{status:403});
 const q=new URL(req.url).searchParams,format=q.get('format')??'pdf',promotion=q.get('promotion')??'',status=q.get('status')??'';
 if(!['pdf','xlsx'].includes(format)||!['','Actif','Suspendu','Sorti','Diplômé','Transféré'].includes(status)||promotion&&!/^[0-9a-f-]{36}$/i.test(promotion))return new Response('Filtre invalide',{status:400});
 const data=await tx(async c=>{
 await c.query('SET TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY');
 const {rows:[year]}=await c.query("SELECT id,label,(now() AT TIME ZONE 'Africa/Lubumbashi')::date::text AS today FROM academic_years WHERE institution_id=$1 AND is_current",[a.institution_id]);if(!year)return null;
 const {rows:[p]}=promotion?await c.query('SELECT code,name FROM promotions WHERE institution_id=$1 AND year_id=$2 AND id::text=$3',[a.institution_id,year.id,promotion]):{rows:[]};if(promotion&&!p)return null;
 const {rows}=await c.query<RosterRow>("SELECT e.anonymous_code AS code,l.nom,l.postnom,l.prenom,l.gender,p.code AS promotion,e.status FROM enrollments e JOIN learners l ON l.institution_id=e.institution_id AND l.id=e.learner_id JOIN promotions p ON p.institution_id=e.institution_id AND p.id=e.promotion_id WHERE e.institution_id=$1 AND e.year_id=$2 AND ($3='' OR p.id::text=$3) AND ($4='' OR e.status=$4) ORDER BY p.code,l.nom,l.postnom,l.prenom,l.id LIMIT 5001",[a.institution_id,year.id,promotion,status]);
 return {institution:a.institution_name,year:year.label,today:year.today,scope:(p?p.code+' — '+p.name:'Toutes promotions')+' / '+(status||'Tous statuts'),rows};
 });
 if(!data)return new Response('Année ou promotion introuvable',{status:404});
 if(data.rows.length>5000)return new Response('Export trop volumineux : sélectionnez une promotion.',{status:413});
 try{return format==='xlsx'?download(await rosterExcel(data),'apprenants-'+data.year+'.xlsx','application/vnd.openxmlformats-officedocument.spreadsheetml.sheet'):download(await rosterPdf(data),'apprenants-'+data.year+'.pdf','application/pdf');}
 catch(e){console.error('roster export failed',e instanceof Error?e.name:'unknown');return new Response('Impossible de générer ce document. Vérifiez les caractères des identités ou utilisez Excel.',{status:422});}
}
