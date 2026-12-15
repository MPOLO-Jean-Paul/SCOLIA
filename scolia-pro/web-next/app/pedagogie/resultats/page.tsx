import Link from 'next/link';
import {redirect,notFound} from 'next/navigation';
import {currentAccount} from '../../../lib/auth';
import {db} from '../../../lib/db';
export const dynamic='force-dynamic';
export default async function Results({searchParams}:{searchParams:Promise<{promotion?:string;period?:string}>}){
 const a=await currentAccount();if(!a)redirect('/');if(!['admin','secretary'].includes(a.role))notFound();
 const i=a.institution_id,q=await searchParams;
 const {rows:promos}=await db().query("SELECT p.id,p.code,p.name,s.kind FROM promotions p JOIN academic_years y ON y.institution_id=p.institution_id AND y.id=p.year_id JOIN institutions s ON s.id=p.institution_id WHERE p.institution_id=$1 AND y.is_current AND s.kind IN ('ITM','IEM') ORDER BY p.code",[i]);
 const promotion=promos.find(p=>p.id===q.promotion),period=['S1','S2','Annuel'].includes(q.period??'')?q.period!:'S1';
 const {rows}=promotion?await db().query(`WITH inputs AS (
 SELECT e.id,e.anonymous_code,c.id AS course_id,c.max_score AS max,c.semester,
 CASE WHEN $3='S1' OR ($3='Annuel' AND c.semester='S1') THEN m1.value WHEN $3='S2' OR ($3='Annuel' AND c.semester='S2') THEN m2.value ELSE round((m1.value+m2.value)/2,2) END AS base,app.value AS support
 FROM enrollments e JOIN courses c ON c.institution_id=e.institution_id AND c.year_id=e.year_id AND c.promotion_id=e.promotion_id AND c.active AND ($3='Annuel' OR c.semester IN ($3,'Annuel'))
 LEFT JOIN course_marks m1 ON m1.institution_id=e.institution_id AND m1.enrollment_id=e.id AND m1.course_id=c.id AND m1.kind='S1'
 LEFT JOIN course_marks m2 ON m2.institution_id=e.institution_id AND m2.enrollment_id=e.id AND m2.course_id=c.id AND m2.kind='S2'
 LEFT JOIN course_marks app ON app.institution_id=e.institution_id AND app.enrollment_id=e.id AND app.course_id=c.id AND app.kind='Appui'
 WHERE e.institution_id=$1 AND e.promotion_id=$2 AND e.status='Actif'
 ), points AS (SELECT *,CASE WHEN base IS NULL THEN NULL ELSE round(base+CASE WHEN base<=max*0.75 THEN least(max-base,coalesce(support,0)*max*0.025) ELSE 0 END,2) END AS retained FROM inputs),
 totals AS (SELECT id,anonymous_code,sum(max) AS max,coalesce(sum(retained),0) AS points,count(*) FILTER(WHERE retained IS NULL)::int AS missing,count(*) FILTER(WHERE retained<max/2)::int AS failed FROM points GROUP BY id,anonymous_code),
 results AS (SELECT *,round(points/nullif(max,0)*100,2) AS percent FROM totals)
 SELECT *,CASE WHEN missing>0 THEN 'Incomplet' WHEN scolia_promotion_eligible($4::text,percent,NULL,NULL,missing=0,failed) THEN 'Admis' ELSE 'Ajourné' END AS outcome,CASE WHEN percent>=90 THEN 'A' WHEN percent>=80 THEN 'B' WHEN percent>=70 THEN 'C' WHEN percent>=60 THEN 'D' ELSE 'E' END AS mention,CASE WHEN missing=0 THEN rank() OVER(PARTITION BY (missing=0) ORDER BY percent DESC) END AS rank FROM results ORDER BY missing,percent DESC,anonymous_code`,[i,promotion.id,period,promotion.kind]):{rows:[]};
 return <div className="workspace"><main><Link href="/pedagogie">Retour à la pédagogie</Link><h1>Résultats provisoires</h1><p>Calcul ITM/IEM : moyenne générale d’au moins 60 % ET réussite de tous les cours (50 % du maxima par cours après appui). Une cote manquante rend le dossier incomplet. Moyenne d’appui sur 10, sans pondération supplémentaire des maxima. Ni jury officiel ni clôture dans cette version.</p><form method="get"><label>Promotion<select name="promotion" defaultValue={promotion?.id??''}><option value="">Choisir</option>{promos.map(p=><option key={p.id} value={p.id}>{p.code} — {p.name}</option>)}</select></label><label>Période<select name="period" defaultValue={period}><option>S1</option><option>S2</option><option>Annuel</option></select></label><button>Calculer</button></form><table><thead><tr><th>Code</th><th>Points</th><th>Maxima</th><th>%</th><th>Manquantes</th><th>Échecs</th><th>Résultat</th><th>Mention</th><th>Rang</th></tr></thead><tbody>{rows.map(r=><tr key={r.id}><td>{r.anonymous_code??'À attribuer'}</td><td>{r.points}</td><td>{r.max}</td><td>{r.percent}</td><td>{r.missing}</td><td>{r.failed}</td><td>{r.outcome}{r.outcome==='Ajourné'&&<small> — {Number(r.percent)<60?'Moyenne inférieure à 60 %':''}{Number(r.percent)<60&&r.failed>0?' ; ':''}{r.failed>0?'Cours en échec':''}</small>}</td><td>{r.mention}</td><td>{r.rank??'—'}</td></tr>)}</tbody></table></main></div>;
}
