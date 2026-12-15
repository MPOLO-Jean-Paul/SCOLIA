import type {ReactNode} from 'react';
export function AccessFrame({title,description,children}:{title:string;description:string;children:ReactNode}){
 return <main className="auth native-access"><div className="access-content"><div className="access-brand"><div className="access-logo"><img src="/scolia.svg" alt="" width="62" height="62"/></div><p className="access-name">SCOLIA Pro</p><p>Gestion scolaire centralisée</p></div><section aria-label={title}><h1>{title}</h1><p>{description}</p>{children}</section></div></main>;
}
