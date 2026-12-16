import Link from 'next/link';
import {Check,ChevronRight,CircleHelp} from '../access-icons';
export function Guide({title,steps,current,description,href,linkLabel}:{title:string;steps:string[];current:number;description:string;href?:string;linkLabel?:string}){
 return <section className="academic-guide" aria-label={title}><h2>{title}</h2><ol className="academic-steps">{steps.map((step,index)=><li key={step} aria-current={index===current?'step':undefined} className={index<current?'complete':index===current?'current':''}><span className="academic-step-number">{index<current?<Check size={15} aria-hidden="true"/>:index+1}</span><span>{step}</span></li>)}</ol><div className="academic-next"><CircleHelp size={20} aria-hidden="true"/><div><strong>{current===steps.length?'Parcours terminé':'Étape suivante'}</strong><p>{description}</p>{href&&linkLabel&&<Link href={href}>{linkLabel} <ChevronRight size={15} aria-hidden="true"/></Link>}</div></div></section>;
}
