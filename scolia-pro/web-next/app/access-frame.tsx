import type {ReactNode} from 'react';
import Link from 'next/link';
export function AccessFrame({title,description,children,ownerAccess=false}:{title:string;description:string;children:ReactNode;ownerAccess?:boolean}){
 return <main className="auth native-access access-entry"><div className="access-content"><div className="access-brand">{ownerAccess?<Link className="access-logo access-owner-entry" href="/plateforme" prefetch={false} aria-label="SCOLIA Pro — accès super-administrateur"><img src="/scolia.svg" alt="" width="62" height="62"/></Link>:<div className="access-logo"><img src="/scolia.svg" alt="SCOLIA Pro" width="62" height="62"/></div>}</div><section aria-label={title}><h1>{title}</h1><p>{description}</p>{children}</section></div></main>;
}
