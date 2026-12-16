import {redirect,notFound} from 'next/navigation';
import {currentAccount} from '../../lib/auth';
import {Learners} from '../learners';
export const dynamic='force-dynamic';
export default async function LearnerPage({searchParams}:{searchParams:Promise<{page?:string;promotion?:string;status?:string;new?:string}>}){
 const a=await currentAccount();if(!a)redirect('/');if(!['admin','secretary'].includes(a.role))notFound();
 const q=await searchParams,page=Math.max(1,Math.min(100000,parseInt(q.page??'1',10)||1));
 return <div className="workspace"><main><Learners institutionId={a.institution_id} page={page} promotion={typeof q.promotion==='string'?q.promotion:''} status={typeof q.status==='string'?q.status:''} newEntry={q.new==='1'}/></main></div>;
}
