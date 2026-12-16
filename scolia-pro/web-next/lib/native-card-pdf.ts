import {PDFDocument,rgb,type PDFPage,type PDFFont} from 'pdf-lib';
import fontkit from '@pdf-lib/fontkit';
import {readFile} from 'node:fs/promises';
import path from 'node:path';
import QRCode from 'qrcode';
// Port of CardDesign.cs, StudentCardPdf.cs and StudentCards.cs. Native ID-1 V6.
export const CARD_LAYOUT='SCOLIA-CARTES-ID1-2026-11-V6';
const mm=(v:number)=>v*72/25.4,W=85.6,H=53.98,margin=16,gx=6,gy=7;
const col=(hex:string)=>rgb(...[1,3,5].map(i=>parseInt(hex.slice(i,i+2),16)/255) as [number,number,number]);
const palette=['#1D4ED8','#D97706','#059669','#7C3AED','#DC2626','#0891B2','#DB2777','#65A30D','#B45309','#4F46E5','#0F766E','#9F1239'];
function extra(i:number){const h=i*137.508%360,c=.78*.7,x=c*(1-Math.abs(h/60%2-1)),m=.78-c;const a=h<60?[c,x,0]:h<120?[x,c,0]:h<180?[0,c,x]:h<240?[0,x,c]:h<300?[x,0,c]:[c,0,x];return '#'+a.map(v=>Math.round(255*(v+m)).toString(16).padStart(2,'0')).join('').toUpperCase();}
export function promotionBands(ids:string[]){const result=new Map<string,string>(),used=new Set<string>();let generated=palette.length;[...new Set(ids.map(s=>s.toUpperCase()))].sort().forEach((id,i)=>{let color=palette[i]??extra(generated++);while(used.has(color))color=extra(generated++);used.add(color);result.set(id,color);});return result;}
const clean=(v:unknown)=>String(v??'').trim().replace(/[\r\n\t]/g,' ');
const upper=(v:unknown)=>clean(v).toLocaleUpperCase('fr-FR');
function join(sep:string,...values:unknown[]){const unique=new Map<string,string>();for(const v of values){const t=clean(v);if(t&&!unique.has(t.toLowerCase()))unique.set(t.toLowerCase(),t);}return [...unique.values()].join(sep);}
function width(font:PDFFont,t:string,size:number,tracking=0){return font.widthOfTextAtSize(t,size)+Math.max(0,[...t].length-1)*size*tracking;}
function split(font:PDFFont,t:string,size:number,max:number,tracking=0){const lines:string[]=[];let row='';for(const word of t.split(/\s+/)){const next=row?row+' '+word:word;if(row&&width(font,next,size,tracking)>max){lines.push(row);row=word;}else row=next;}if(row)lines.push(row);return lines;}
function ems(t:string){return [...t].reduce((n,c)=>n+(.06+(c===' '?.28:"•·.,:'".includes(c)?.32:'Ilij1'.includes(c)?.34:'MWmw'.includes(c)?.88:/\p{Lu}/u.test(c)?.7:/\d/.test(c)?.64:.58)),0);}
export async function nativeCardPdf(cards:{code:string;snapshot:any;promotion_id:string}[],header:any,ids:string[],copies=1){
 const pdf=await PDFDocument.create();pdf.registerFontkit(fontkit);pdf.setTitle('Cartes d’accès aux examens');pdf.setCreator(CARD_LAYOUT);
 const font=async(n:string)=>pdf.embedFont(await readFile(path.join(process.cwd(),'assets/card-fonts',n+'.ttf')),{subset:true});
 const [serif,bold,medium,roboto]=await Promise.all([font('LiberationSerif-Regular'),font('Montserrat-Bold'),font('Montserrat-Medium'),font('Roboto-Regular')]);
 const logo=await pdf.embedPng(header.logo_png),bands=promotionBands(ids),pw=mm(210),ph=mm(297);
 const school=upper(header.institute||header.name),department=upper(join(' · ',header.direction,header.division)||header.ministry),contacts=[join('  ·  ',header.phone?'Tél. '+header.phone:'',header.email,header.website),join(', ',header.address||header.school_address,header.city_zone||header.city,header.country)].filter(Boolean);
 const all=cards.flatMap(c=>Array.from({length:copies},()=>c));
 let page:PDFPage;
 for(const [index,card] of all.entries()){
 if(index%8===0){page=pdf.addPage([pw,ph]);for(let r=0;r<4;r++)for(let k=0;k<10;k++)page.drawRectangle({x:mm(margin+W+gx/2-.15),y:ph-mm(margin+r*(H+gy)+k*5+2.5),width:mm(.3),height:mm(2.5),color:col('#8A96A6')});for(let r=0;r<3;r++)for(let k=0;k<35;k++)page.drawRectangle({x:mm(margin+k*5),y:ph-mm(margin+H+r*(H+gy)+gy/2+.15),width:mm(2.5),height:mm(.3),color:col('#8A96A6')});}
 const slot=index%8,left=mm(margin+(slot%2)*(W+gx)),top=ph-mm(margin+Math.floor(slot/2)*(H+gy)),s=card.snapshot;
 const rect=(x:number,y:number,w:number,h:number,color:string,border?:string)=>page!.drawRectangle({x:left+mm(x),y:top-mm(y+h),width:mm(w),height:mm(h),color:col(color),...(border?{borderColor:col(border),borderWidth:.4}:{})});
 const image=(x:number,y:number,size:number)=>{const scale=Math.min(mm(size)/logo.width,mm(size)/logo.height),w=logo.width*scale,h=logo.height*scale;page!.drawImage(logo,{x:left+mm(x)+(mm(size)-w)/2,y:top-mm(y+size)+(mm(size)-h)/2,width:w,height:h});};
 function text(t:string,font:PDFFont,size:number,x:number,y:number,w:number,color:string,tracking=0,center=false){
 const max=mm(w);if(width(font,t,size,tracking)>max)size*=max/width(font,t,size,tracking);const start=left+mm(x)+(center?(max-width(font,t,size,tracking))/2:0),baseline=top-mm(y)-font.heightAtSize(size,{descender:false});if(!tracking){page!.drawText(t,{font,size,x:start,y:baseline,color:col(color)});}else{let cursor=start;for(const c of t){page!.drawText(c,{font,size,x:cursor,y:baseline,color:col(color)});cursor+=font.widthOfTextAtSize(c,size)+size*tracking;}}return {start,baseline,length:width(font,t,size,tracking)};
 }
 rect(0,0,W,H,'#FFFFFF','#C9CFD8');const hx=(W-(11+1.8+41))/2,tx=hx+12.8;
 image(hx,2.9+(13.2-11)/2,11);
 let ns=school.length<=46?6.7:school.length<=60?5.9:school.length<=78?5.1:4.4;let names=split(serif,school,ns,mm(41),.02);while(names.length>2&&ns>2){ns-=.1;names=split(serif,school,ns,mm(41),.02);}
 // Match the native HeaderText column: line height within a text block, spacing only between blocks.
 const blocks:{lines:string[];font:PDFFont;size:number;tracking:number;color:string;lineHeight:number}[]=[
  {lines:names,font:serif,size:ns,tracking:.02,color:'#2B2F36',lineHeight:ns*1.02},
  ...(department?[{lines:split(serif,department,3.5,mm(41),.08),font:serif,size:3.5,tracking:.08,color:'#2B2F36',lineHeight:serif.heightAtSize(3.5,{descender:true})}]:[]),
  ...contacts.map(t=>({lines:split(roboto,t,3.1,mm(41)),font:roboto,size:3.1,tracking:0,color:'#4A5058',lineHeight:3.1*1.05}))
 ];
 const ruleIndex=blocks.length-contacts.length,gap=mm(.35),ruleHeight=mm(.25)+.45;
 const total=blocks.reduce((n,b)=>n+b.lines.length*b.lineHeight,0)+Math.max(0,blocks.length-1)*gap+(contacts.length?ruleHeight+gap:0);
 const factor=Math.min(1,mm(13.2)/total);let y=2.9+(13.2-total*factor/mm(1))/2;
 for(let i=0;i<blocks.length;i++){
  if(contacts.length&&i===ruleIndex){
   y+=.25*factor;
   const ruleY=top-mm(y)-.225*factor;
   page!.drawLine({start:{x:left+mm(tx),y:ruleY},end:{x:left+mm(tx+41),y:ruleY},color:col('#4A5058'),thickness:.45*factor});
   y+=(.45+gap)*factor/mm(1);
  }
  const b=blocks[i],leading=(b.lineHeight-b.font.heightAtSize(b.size,{descender:true}))/2;
  for(const line of b.lines){
   text(line,b.font,b.size*factor,tx,y+leading*factor/mm(1),41,b.color,b.tracking);
   y+=b.lineHeight*factor/mm(1);
  }
  if(i<blocks.length-1)y+=gap*factor/mm(1);
 }
 const matrix=QRCode.create('SCOLIA-EXAM:'+card.code,{errorCorrectionLevel:'M'}).modules,qr=mm(9.4),u=qr/(matrix.size+8),qx=left+mm(W-2.1-9.4),qy=top-mm(2.1+9.4);
 for(let r=0;r<matrix.size;r++)for(let c=0;c<matrix.size;c++)if(matrix.get(r,c))page!.drawRectangle({x:qx+(c+4)*u,y:qy+(matrix.size-r+3)*u,width:u+.005,height:u+.005,color:col('#13294B')});
 const session='Session '+String(s.starts_on).slice(0,4),title=text(session,bold,15.5,0,17.6,W,'#6A6FB8',0,true);page!.drawLine({start:{x:title.start,y:title.baseline-2},end:{x:title.start+title.length,y:title.baseline-2},thickness:15.5*.055,color:col('#6A6FB8')});
 const first=clean(s.prenom),display=first===upper(first)?first.toLocaleLowerCase('fr-FR').replace(/(^|[ -])\p{L}/gu,t=>t.toLocaleUpperCase('fr-FR')):first;
 const identity=['MATRICULE : '+upper(s.anonymous_code),'NOMS : '+[upper(s.nom),upper(s.postnom),display].filter(Boolean).join(' '),'PROMOTION : '+upper(s.promotion)];
 if([s.nom,s.postnom,s.prenom].some(t=>clean(t).length>60))throw Error('Identity too long');
 const iw=W-9.5-2.2;let size=Math.max(4.2,Math.min(7.3,mm(iw)/(Math.max(...identity.map(ems))*1.08)));size=Math.min(size,...identity.map(t=>size*mm(iw)/width(medium,t,size,.06)));if(size<4.2)throw Error('Identity too long');identity.forEach((t,i)=>text(t,medium,size,9.5,28.3+i*4.75,iw,'#4B525C',.06));
 image(W-2.6-10,H-3.4-1.3-10,10);rect(0,H-3.4,W,3.4,bands.get(card.promotion_id.toUpperCase())??palette[0]);
 }
 return pdf.save();
}
