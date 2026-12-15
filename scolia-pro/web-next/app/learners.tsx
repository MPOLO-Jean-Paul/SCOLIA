import Link from 'next/link';
import {db} from '../lib/db';
import {Form} from './forms';
import {LearnerSearch} from './learner-search';
import {identityFields} from './learner-fields';
export async function Learners({institutionId:i,page=1,promotion='',status=''}:{institutionId:string;page?:number;promotion?:string;status?:string}){
 const [promos,list]=await Promise.all([
 db().query('SELECT p.id,p.code,p.name FROM promotions p JOIN academic_years y ON y.id=p.year_id AND y.institution_id=p.institution_id WHERE p.institution_id=$1 AND y.is_current AND NOT y.closed AND p.active ORDER BY p.code',[i]),
 db().query("SELECT l.id,l.nom,l.postnom,l.prenom,l.gender,l.guardian_phone,p.code AS promotion,e.anonymous_code,e.status,y.label AS year FROM learners l LEFT JOIN academic_years cy ON cy.institution_id=l.institution_id AND cy.is_current LEFT JOIN enrollments e ON e.institution_id=l.institution_id AND e.learner_id=l.id AND e.year_id=cy.id LEFT JOIN promotions p ON p.institution_id=e.institution_id AND p.id=e.promotion_id LEFT JOIN academic_years y ON y.institution_id=e.institution_id AND y.id=e.year_id WHERE l.institution_id=$1 AND ($2='' OR p.id::text=$2) AND ($3='' OR e.status=$3) ORDER BY l.nom,l.postnom,l.prenom,l.id LIMIT 51 OFFSET $4",[i,promotion,status,(page-1)*50])
 ]);
 const options:[string,string][]=promos.rows.map(p=>[p.id,p.code+' — '+p.name]);
 const next=(n:number)=>'/?'+new URLSearchParams({page:String(n),promotion,status}).toString()+'#apprenants';
 return <section id="apprenants"><h2>Apprenants</h2><p>Consultez les dossiers et les inscriptions de l’année courante.</p><LearnerSearch/>
 <details><summary>Nouvelle inscription</summary>{options.length?<Form action="learner" label="Enregistrer l’inscription" fields={[{name:'promotion_id',label:'Promotion',options},{name:'enrolled_on',label:'Date d’inscription',type:'date',initial:new Intl.DateTimeFormat('sv-SE',{timeZone:'Africa/Lubumbashi'}).format(new Date())},...identityFields(),{name:'confirm_duplicate',label:'Homonyme',options:[['no','Vérifier les doublons'],['yes','Autre personne : inscription confirmée']]}]}/>:<p>Créez une promotion active et sélectionnez une année courante dans Paramètres.</p>}</details>
 <form method="get" action="/#apprenants"><label>Promotion<select name="promotion" defaultValue={promotion}><option value="">Toutes</option>{options.map(([v,l])=><option key={v} value={v}>{l}</option>)}</select></label><label>Statut<select name="status" defaultValue={status}><option value="">Tous</option>{['Actif','Suspendu','Sorti','Diplômé','Transféré'].map(v=><option key={v}>{v}</option>)}</select></label><button>Filtrer</button></form>
 <div className="table-scroll"><table><thead><tr><th>Code anonyme</th><th>Nom</th><th>Post-nom</th><th>Prénom</th><th>Sexe</th><th>Promotion</th><th>Contact parent</th><th>Statut</th></tr></thead><tbody>{list.rows.slice(0,50).map(l=><tr key={l.id}><td>{l.anonymous_code??'À attribuer'}</td><td><Link href={'/apprenants/'+l.id}>{l.nom}</Link></td><td>{l.postnom}</td><td>{l.prenom}</td><td>{l.gender??'—'}</td><td>{l.promotion??'—'}</td><td>{l.guardian_phone??'—'}</td><td>{l.status??'Non inscrit'}</td></tr>)}</tbody></table></div>{!list.rows.length&&<p>Aucun dossier.</p>}<p>Page {page} {page>1&&<Link href={next(page-1)}>Précédente</Link>} {list.rows.length>50&&<Link href={next(page+1)}>Suivante</Link>}</p></section>;
}
