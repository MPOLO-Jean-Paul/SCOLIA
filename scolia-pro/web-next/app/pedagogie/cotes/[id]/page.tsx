import Link from 'next/link';
import {redirect,notFound} from 'next/navigation';
import {currentAccount} from '../../../../lib/auth';
import {tx} from '../../../../lib/db';
import {periodLocked} from '../../../../lib/deliberations';
import {courseAccess,kindsFor} from '../../../../lib/marks';
import {Form} from '../../../forms';
import {Guide} from '../../guide';
export const dynamic='force-dynamic';
export default async function MarkPage({params,searchParams}:{params:Promise<{id:string}>;searchParams:Promise<{kind?:string}>}){
 const a=await currentAccount();if(!a)redirect('/');const {id}=await params;const requested=(await searchParams).kind;
 const data=await tx(async c=>{
  const course=await courseAccess(c,a,id);if(!course)return null;
  const kinds=kindsFor(course.semester),kind=kinds.includes(requested??'')?requested!:kinds[0];
  if(!kind)return null;
  const {rows}=await c.query("SELECT e.anonymous_code,m.value::text FROM enrollments e LEFT JOIN course_marks m ON m.institution_id=e.institution_id AND m.enrollment_id=e.id AND m.course_id=$3 AND m.kind=$4 WHERE e.institution_id=$1 AND e.promotion_id=$2 AND e.year_id=$5 AND e.status='Actif' ORDER BY e.anonymous_code NULLS LAST",[a.institution_id,course.promotion_id,id,kind,course.year_id]);
  const {rows:[submission]}=await c.query('SELECT submitted_at::text FROM mark_submissions WHERE institution_id=$1 AND course_id=$2 AND kind=$3',[a.institution_id,id,kind]);
  const locked=await periodLocked(c,a.institution_id,course.promotion_id,course.semester,kind);return {course,kinds,kind,rows,submission,locked};
 });if(!data)notFound();
 const {course,kinds,kind,rows,submission,locked}=data,write=!locked&&course.active&&course.is_current&&!course.closed&&!submission,admin=a.role!=='teacher';
 const graded=rows.filter(r=>r.value!==null).length,missingCode=rows.filter(r=>!r.anonymous_code).length;
 const complete=rows.length>0&&graded===rows.length&&missingCode===0;
 return <div className="workspace"><main><Link href="/pedagogie">Retour aux cours</Link><h1>{course.name} — Cotation anonyme</h1><p>{course.promotion_code} · {kind} · Maxima {kind==='Appui'?10:course.max_score}</p><nav>{kinds.map(k=><Link key={k} href={'/pedagogie/cotes/'+id+'?kind='+k}>{k}</Link>)}</nav><Guide title="Parcours de cotation" steps={['Sélectionner la période','Encoder les notes','Remettre la feuille']} current={locked||submission?3:complete?2:1} description={locked?'Délibération clôturée : les notes ne sont plus modifiables.':submission?'Feuille remise ; elle est maintenant verrouillée.':!write?'Cette feuille n’est pas modifiable.':!rows.length?'Aucun apprenant actif : contactez le secrétariat.':missingCode?'Des codes anonymes manquent. Demandez leur attribution au secrétariat avant la remise.':complete?'Toutes les cotes sont renseignées. Vérifiez la feuille avant de la remettre.':'Saisissez une cote avec le code anonyme de l’apprenant.'}/><section className="mark-progress"><p>{graded} / {rows.length} cotes · {missingCode} code(s) à attribuer</p><progress max={Math.max(1,rows.length)} value={graded} aria-label="Avancement de la cotation"/></section>{locked&&<p>Délibération clôturée : feuille verrouillée.</p>}{submission&&<p>Feuille remise le {submission.submitted_at}. Encodage verrouillé.</p>}{write&&<Form action="mark-save" label="Enregistrer la cote" hidden={{course_id:id,kind}} fields={[{name:'code',label:'Code anonyme'},{name:'value',label:admin?'Cote (vide pour effacer)':'Cote',optional:admin}]}/>}<details className="guided-disclosure" open><summary>Feuille des cotes <small>{graded} / {rows.length}</small></summary><div className="table-scroll"><table><thead><tr><th>Code anonyme</th><th>Cote</th></tr></thead><tbody>{rows.filter(r=>r.anonymous_code).map(r=><tr key={r.anonymous_code}><td>{r.anonymous_code}</td><td>{r.value??'—'}</td></tr>)}</tbody></table></div></details>{write&&complete&&<details className="guided-disclosure"><summary>Remettre la feuille</summary><p>La remise verrouille l’encodage jusqu’à un éventuel renvoi autorisé.</p><Form action="mark-submit" label="Remettre définitivement la feuille" fields={[]} hidden={{course_id:id,kind}}/></details>}{admin&&submission&&!locked&&course.active&&course.is_current&&!course.closed&&<details className="guided-disclosure"><summary>Renvoyer la feuille pour correction</summary><Form action="mark-return" label="Renvoyer la feuille" hidden={{course_id:id,kind}} fields={[{name:'reason',label:'Motif du renvoi'}]}/></details>}</main></div>;
}
