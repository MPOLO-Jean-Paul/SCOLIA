import {ImageResponse} from 'next/og';
import {createElement as h} from 'react';
export const runtime='nodejs';
export async function GET(_req:Request,{params}:{params:Promise<{size:string}>}){
 const {size}=await params;if(!['192','512','192-maskable','512-maskable'].includes(size))return new Response('Not found',{status:404});
 const n=Number(size.split('-')[0]),scale=size.endsWith('-maskable')?.54:.82,logo=h('svg',{width:n*scale,height:n*scale,viewBox:'40 40 432 432'},h('g',{fill:'none',strokeWidth:62,strokeLinecap:'round',strokeLinejoin:'round'},h('path',{d:'M330 118 H206 Q148 118 148 176 Q148 234 206 234 H226',stroke:'#1D4ED8'}),h('path',{d:'M286 278 H306 Q364 278 364 336 Q364 394 306 394 H182',stroke:'#16A34A'})),h('circle',{cx:418,cy:118,r:38,fill:'#1D4ED8'}),h('circle',{cx:94,cy:394,r:38,fill:'#16A34A'}));
 return new ImageResponse(h('div',{style:{display:'flex',width:'100%',height:'100%',alignItems:'center',justifyContent:'center',background:'#fff'}},logo),{width:n,height:n,headers:{'Cache-Control':'public,max-age=86400'}});
}
