'use client';
import Link from 'next/link';
import {useRouter} from 'next/navigation';
import {useRef,useState,useEffect,type FormEvent,type ReactNode} from 'react';
import {Building2,SchoolActivity,UniversityProfile,MedicalProfile,ChevronRight,ArrowLeft,ArrowRight,Check,KeyRound,UserRound,Mail,LockKeyhole,Eye,EyeOff} from '../access-icons';

const profiles=[
 // The native ItmIm profile shares one workflow. ITM is the canonical Web creation kind; existing IEM tenants remain supported.
 {value:'ITM',title:'ITM / IEM',description:'Instituts techniques médicaux et d’enseignement médical',Icon:MedicalProfile},
 {value:'EPST',title:'Établissement scolaire',description:'Maternelle, primaire, secondaire et complexes scolaires',Icon:SchoolActivity},
 {value:'ESU',title:'Université / institut supérieur',description:'Enseignement supérieur et système LMD',Icon:UniversityProfile}
] as const;
const titles=['Type d’établissement','Identité de l’établissement','Compte et sécurité'];
type Values={kind:string;setup_code:string;slug:string;institution_name:string;name:string;email:string;password:string;confirm_password:string};
export function SetupWizard(){
 const router=useRouter(),body=useRef<HTMLDivElement>(null),heading=useRef<HTMLHeadingElement>(null),inFlight=useRef(false);
 const [step,setStep]=useState(0),[values,setValues]=useState<Values>({kind:'',setup_code:'',slug:'',institution_name:'',name:'',email:'',password:'',confirm_password:''});
 const [busy,setBusy]=useState(false),[message,setMessage]=useState(''),[shown,setShown]=useState<Record<string,boolean>>({});
 function update(key:keyof Values,value:string){setValues(v=>({...v,[key]:value}));setMessage('');}
 function move(next:number){setMessage('');setShown({});setStep(next);}
 useEffect(()=>{body.current?.scrollTo({top:0});heading.current?.focus({preventScroll:true});},[step]);
 const selected=profiles.find(p=>p.value===values.kind);
 function field(key:keyof Values,label:string,placeholder:string,Icon:typeof Building2,options:{type?:string;max?:number;min?:number;pattern?:string;autoComplete?:string}={}):ReactNode{
  const isPassword=options.type==='password';
  return <label className="setup-field" key={key}><span className="access-sr-only">{label}</span><span className="access-field"><Icon aria-hidden="true"/><input name={key} aria-label={label} value={values[key]} onChange={e=>update(key,e.target.value)} placeholder={placeholder} type={isPassword&&shown[key]?'text':options.type??'text'} required maxLength={options.max??120} minLength={options.min} pattern={options.pattern} autoComplete={options.autoComplete} autoCapitalize={['slug','email','setup_code','password','confirm_password'].includes(key)?'none':undefined} spellCheck={false}/>{isPassword&&<button type="button" className="access-eye" aria-label={(shown[key]?'Masquer ':'Afficher ')+(key==='password'?'le mot de passe':'la confirmation')} aria-pressed={!!shown[key]} onClick={()=>setShown(v=>({...v,[key]:!v[key]}))}>{shown[key]?<EyeOff size={20}/>:<Eye size={20}/>}</button>}</span></label>;
 }
 async function submit(e:FormEvent<HTMLFormElement>){
  e.preventDefault();if(inFlight.current)return;
  if(step===0){if(!selected){setMessage('Choisissez le type de votre établissement.');return;}move(1);return;}
  if(step===1){if(!values.institution_name.trim()){setMessage('Renseignez le nom officiel.');return;}move(2);return;}
  if(!values.name.trim()){setMessage('Renseignez votre nom complet.');return;}
  if(values.password.length<12||values.password!==values.confirm_password){setMessage('Les mots de passe doivent correspondre et contenir au moins 12 caractères.');return;}
  inFlight.current=true;setBusy(true);setMessage('');
  try{
   const res=await fetch('/api/institution-setup',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(values)});
   const data=await res.json();
   if(!res.ok){if(res.status===403||res.status===409){setStep(1);setShown({});}setMessage(data.error||'La configuration n’a pas abouti.');return;}
   setValues({kind:'',setup_code:'',slug:'',institution_name:'',name:'',email:'',password:'',confirm_password:''});
   router.replace('/?configured=1');router.refresh();
  }catch{setMessage('Connexion interrompue. Vérifiez si votre établissement a été créé avant de réessayer.');}
  finally{inFlight.current=false;setBusy(false);}
 }
 return <main className="auth native-access setup-wizard-page">
 <header className="setup-wizard-header"><div className="setup-wizard-brand"><img src="/scolia.svg" alt="" width="34" height="34"/><div><h1>Configuration</h1><span>Étape {step+1} sur 3</span></div></div><progress aria-label={'Étape '+(step+1)+' sur 3'} max={3} value={step+1}/></header>
 <form onSubmit={submit} className="setup-wizard-form" aria-busy={busy}>
 <div className="setup-wizard-body" ref={body}><div className="setup-wizard-inner">
 <h2 ref={heading} tabIndex={-1}>{titles[step]}</h2>
 <fieldset disabled={busy} className="setup-wizard-fields">
 {step===0&&<><p>Bienvenue dans SCOLIA Pro. Choisissez le profil qui correspond à votre établissement.</p><div className="setup-profile-list" role="radiogroup" aria-label="Type d’établissement">{profiles.map(({value,title,description,Icon})=><label className="setup-profile" key={value} data-selected={values.kind===value} data-profile={value}><input type="radio" name="kind" value={value} checked={values.kind===value} onChange={()=>update('kind',value)} required/><span className="setup-profile-icon"><Icon size={24} aria-hidden="true"/></span><span className="setup-profile-copy"><strong>{title}</strong><small>{description}</small></span>{values.kind===value?<Check size={20} aria-hidden="true"/>:<ChevronRight size={20} aria-hidden="true"/>}</label>)}</div><div className="setup-existing"><Link href="/">Mon établissement existe déjà</Link><Link href="/activation">J’ai reçu une invitation à un compte</Link></div></>}
 {step===1&&<><p>Renseignez les informations essentielles de votre établissement.</p><div className="setup-selection"><Building2 size={20} aria-hidden="true"/><span>{selected?.title} · {selected?.description}</span></div>{field('institution_name','Nom de l’établissement','Nom officiel de l’établissement',Building2)}{field('slug','Identifiant de l’établissement','Identifiant (ex. mon-ecole)',Building2,{max:60,min:3,pattern:'[a-z0-9\\-]{3,60}',autoComplete:'off'})}<small className="setup-hint">L’identifiant servira à la connexion : minuscules, chiffres et tirets.</small>{field('setup_code','Code de configuration','Code de configuration à usage unique',KeyRound,{max:43,min:43,pattern:'[A-Za-z0-9_\\-]{43}',autoComplete:'off'})}<small className="setup-hint">Code délivré par JP Services. Il ne permet pas de rejoindre une école existante.</small></>}
 {step===2&&<><p>Créez le premier compte administrateur de votre établissement.</p>{field('name','Nom complet de l’administrateur','Nom complet de l’administrateur',UserRound,{autoComplete:'name'})}{field('email','Adresse e-mail','Votre adresse e-mail',Mail,{type:'email',max:254,autoComplete:'email'})}{field('password','Mot de passe','Mot de passe (12 caractères min.)',LockKeyhole,{type:'password',max:128,min:12,autoComplete:'new-password'})}{field('confirm_password','Confirmer le mot de passe','Confirmer le mot de passe',LockKeyhole,{type:'password',max:128,min:12,autoComplete:'new-password'})}<div className="setup-hint" aria-live="polite">{values.password.length>=12?'Longueur suffisante.':values.password.length+' / 12 caractères minimum.'}{values.confirm_password&&values.password!==values.confirm_password?' Les mots de passe ne correspondent pas.':''}</div><div className="setup-review"><strong>{values.institution_name}</strong><span>{values.slug} · {selected?.title}</span><small>Après création, connectez-vous puis configurez les années et promotions.</small></div></>}
 </fieldset>
 {message&&<p className="setup-error" role="alert">{message}</p>}
 </div></div>
 <footer className="setup-wizard-footer"><div>{step===0?<Link href="/" className="setup-secondary"><ArrowLeft size={17} aria-hidden="true"/> Retour</Link>:<button className="setup-secondary" type="button" disabled={busy} onClick={()=>move(step-1)}><ArrowLeft size={17} aria-hidden="true"/> Précédent</button>}<button className="setup-primary" type="submit" disabled={busy||step===0&&!selected}>{busy?'Création…':step===2?'Créer mon établissement':'Suivant'}{!busy&&step<2&&<ArrowRight size={17} aria-hidden="true"/>}</button></div></footer>
 </form></main>;
}
