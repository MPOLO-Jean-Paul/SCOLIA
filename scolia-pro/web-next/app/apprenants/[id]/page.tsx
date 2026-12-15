import Link from 'next/link';
import {notFound,redirect} from 'next/navigation';
import {currentAccount} from '../../../lib/auth';
import {db} from '../../../lib/db';
import {Form} from '../../forms';
import {identityFields} from '../../learner-fields';
export const dynamic='force-dynamic';
export default async function LearnerDetail({params}:{params:Promise<{id:string}>}){
 const a=await currentAccount();if(!a)redirect('/');if(!['admin','secretary'].includes(a.role))notFound();
 const {id}=await params;if(!/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(id))notFound();
 const i=a.institution_id;
 const {rows:[l]}=await db().query('SELECT id,nom,postnom,prenom,gender,birth_date::text,birth_place,address,guardian_name,guardian_phone,guardian_phone2,version FROM learners WHERE institution_id=$1 AND id=$2',[i,id]);if(!l)notFound();
 const [history,promos]=await Promise.all([db().query('SELECT y.label,p.code,p.name,e.enrolled_on::text,e.status,e.is_reenrollment FROM enrollments e JOIN academic_years y ON y.institution_id=e.institution_id AND y.id=e.year_id JOIN promotions p ON p.institution_id=e.institution_id AND p.id=e.promotion_id WHERE e.institution_id=$1 AND e.learner_id=$2 ORDER BY y.start_date DESC',[i,id]),db().query('SELECT p.id,p.code,p.name FROM promotions p JOIN academic_years y ON y.institution_id=p.institution_id AND y.id=p.year_id WHERE p.institution_id=$1 AND p.active AND y.is_current AND NOT y.closed ORDER BY p.code',[i])]);
 return <div className="workspace"><main><Link href="/#apprenants">Retour aux apprenants</Link><h1>{l.nom} {l.postnom} {l.prenom}</h1><section><h2>Identité et contacts</h2><Form action="learner-update" label="Enregistrer les modifications" fields={identityFields(l)} hidden={{id,version:String(l.version)}}/></section><section><h2>Historique scolaire</h2><div className="table-scroll"><table><thead><tr><th>Année</th><th>Promotion</th><th>Date</th><th>Statut</th><th>Type</th></tr></thead><tbody>{history.rows.map((e,k)=><tr key={k}><td>{e.label}</td><td>{e.code} — {e.name}</td><td>{e.enrolled_on}</td><td>{e.status}</td><td>{e.is_reenrollment?'Réinscription':'Inscription'}</td></tr>)}</tbody></table></div>{promos.rows.length>0&&history.rows.length>0&&<details><summary>Réinscrire dans l’année courante</summary><Form action="learner-reenroll" label="Réinscrire" hidden={{id}} fields={[{name:'promotion_id',label:'Promotion',options:promos.rows.map(p=>[p.id,p.code+' — '+p.name])},{name:'enrolled_on',label:'Date',type:'date'}]}/></details>}</section></main></div>;
}
