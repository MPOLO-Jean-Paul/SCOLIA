import type {ReactNode} from 'react';
export function AccessFrame({title,description,children}:{title:string;description:string;children:ReactNode}){
 return <main className="auth native-access access-entry"><div className="access-content"><div className="access-brand"><div className="access-logo"><img src="/scolia.svg" alt="SCOLIA Pro" width="62" height="62"/></div></div><section aria-label={title}><h1>{title}</h1><p>{description}</p>{children}</section></div></main>;
}
