import {currentAccount} from '../../../../lib/auth';
import {financeRoles} from '../../../../lib/finance';
import {tx} from '../../../../lib/db';
import {monthlyBase,monthlyFilter,monthlySearch,monthlyColumns,monthlyStatus,monthlyStates} from '../../../../lib/monthly-report';
import {monthlyPdf,monthlyExcel,download} from '../../../../lib/exports';
export const runtime='nodejs';
export const dynamic='force-dynamic';
export async function GET(req:Request){
 const a=await currentAccount();if(!a)return new Response('Connexion requise',{status:401});if(!financeRoles.includes(a.role))return new Response('Accès refusé',{status:403});
 const q=new URL(req.url).searchParams,format=q.get('format')??'pdf',month=q.get('month')??'',promotion=q.get('promotion')??'',state=q.get('state')??'all',search=(q.get('q')??'').trim().slice(0,100),terms=search.toLocaleLowerCase('fr').split(/\s+/).filter(Boolean);
 if(!['pdf','xlsx'].includes(format)||!monthlyStates.includes(state)||!month)return new Response('Filtre invalide',{status:400});
 const data=await tx(async c=>{
 await c.query('SET TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY');
 const i=a.institution_id;
 const {rows:[m]}=await c.query("SELECT b.id,to_char(b.month_start,'YYYY-MM') AS month,b.due_date::text,y.label AS year,s.currency_symbol,(now() AT TIME ZONE 'Africa/Lubumbashi')::date::text AS today FROM billing_periods b JOIN academic_years y ON y.institution_id=b.institution_id AND y.id=b.year_id JOIN institutions s ON s.id=b.institution_id WHERE b.institution_id=$1 AND b.id::text=$2 AND y.is_current",[i,month]);if(!m)return null;
 const {rows:[p]}=promotion?await c.query('SELECT p.code FROM promotions p JOIN academic_years y ON y.institution_id=p.institution_id AND y.id=p.year_id WHERE p.institution_id=$1 AND p.id::text=$2 AND y.is_current',[i,promotion]):{rows:[]};if(promotion&&!p)return null;
 const {rows}=await c.query(monthlyColumns+monthlyBase+monthlyFilter+monthlySearch+' ORDER BY l.nom,l.postnom,l.prenom,e.id LIMIT 5001 OFFSET $6',[i,month,promotion,state,m.today,0,terms]);
 return {institution:a.institution_name,year:m.year,month:m.month,due:m.due_date,today:m.today,symbol:m.currency_symbol,scope:(p?.code??'Toutes promotions')+' — '+(({all:'Tous',paid:'Soldé',partial:'Partiel',unpaid:'Non payé',late:'En retard',covered:'Pris en charge'} as Record<string,string>)[state]??state)+(search?' — Recherche : '+search:''),rows:rows.map(r=>({code:r.anonymous_code??'',name:[r.nom,r.postnom,r.prenom].join(' '),promotion:r.code,amount:r.amount,paid:r.paid,covered:r.covered,remaining:r.remaining,status:monthlyStatus(r,m.today),receipt:r.receipt_number??''}))};
 });
 if(!data)return new Response('Mois ou promotion introuvable',{status:404});if(data.rows.length>5000)return new Response('Export trop volumineux : affinez les filtres.',{status:413});
 try{return format==='xlsx'?download(await monthlyExcel(data),'suivi-'+data.month+'.xlsx','application/vnd.openxmlformats-officedocument.spreadsheetml.sheet'):download(await monthlyPdf(data),'suivi-'+data.month+'.pdf','application/pdf');}catch(e){console.error('monthly export failed',e instanceof Error?e.name:'unknown');return new Response('Impossible de générer le document. Essayez Excel.',{status:422});}
}
