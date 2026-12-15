import {PDFDocument,StandardFonts,rgb,type PDFFont,type PDFPage} from 'pdf-lib';
import ExcelJS from 'exceljs';
import QRCode from 'qrcode';
const ink=rgb(.11,.15,.21),muted=rgb(.35,.39,.45),blue=rgb(.04,.22,.48),line=rgb(.82,.85,.89);
const W=595.28,H=841.89,M=42;
function fit(v:unknown,font:PDFFont,size:number,width:number){
 const t=String(v??'—').replace(/[\r\n\t]/g,' ');
 // Never silently substitute unsupported letters in an official identity.
 font.encodeText(t);
 if(font.widthOfTextAtSize(t,size)<=width)return t;
 let out='';for(const ch of t){if(font.widthOfTextAtSize(out+ch+'…',size)>width)break;out+=ch;}return out+'…';
}
function wrap(v:unknown,font:PDFFont,size:number,width:number){
 const t=String(v??'—').replace(/[\r\n\t]/g,' ');font.encodeText(t);
 const rows:string[]=[];let row='';
 for(const ch of t){if(row&&font.widthOfTextAtSize(row+ch,size)>width){rows.push(row.trimEnd());row='';}row+=ch;}
 rows.push(row.trim());return rows;
}
function txt(page:PDFPage,font:PDFFont,value:unknown,x:number,y:number,size=10,color=ink,width=W-M-x){page.drawText(fit(value,font,size,width),{x,y,font,size,color});}
function rule(page:PDFPage,y:number){page.drawLine({start:{x:M,y},end:{x:W-M,y},thickness:.6,color:line});}
async function doc(){const pdf=await PDFDocument.create();const font=await pdf.embedFont(StandardFonts.Helvetica);const bold=await pdf.embedFont(StandardFonts.HelveticaBold);pdf.setCreator('SCOLIA Pro Web');return {pdf,font,bold};}
export type RosterRow={code:string|null;nom:string;postnom:string;prenom:string;gender:string|null;promotion:string;status:string};
export type Roster={institution:string;year:string;scope:string;today:string;rows:RosterRow[]};
export async function rosterPdf(data:Roster){
 const {pdf,font,bold}=await doc();pdf.setTitle('Liste des apprenants');
 let page:PDFPage,y=0;const header=()=>{
 page=pdf.addPage([W,H]);txt(page,bold,data.institution,M,H-48,14,blue);txt(page,bold,'LISTE DES APPRENANTS',M,H-75,17);txt(page,font,'Année : '+data.year+'  |  '+data.scope,M,H-96,10,muted);txt(page,font,'Édité le '+data.today+'  |  Effectif : '+data.rows.length,M,H-114,9,muted);
 y=H-143;page.drawRectangle({x:M,y:y-8,width:W-2*M,height:24,color:rgb(.93,.95,.98)});txt(page,bold,'N°',M+4,y,9);txt(page,bold,'Code',M+34,y,9);txt(page,bold,'Nom complet',M+115,y,9);txt(page,bold,'Sexe',M+355,y,9);txt(page,bold,'Classe',M+390,y,9);txt(page,bold,'Statut',M+445,y,9);y-=25;
 };
 header();
 data.rows.forEach((r,index)=>{
 const names=wrap([r.nom,r.postnom,r.prenom].join(' '),font,9,230);
 const height=Math.max(24,names.length*12+9);if(y-height<55)header();
 txt(page!,font,index+1,M+4,y,9,ink,28);txt(page!,font,r.code??'—',M+34,y,9,ink,78);
 names.forEach((name,n)=>txt(page!,font,name,M+115,y-n*12,9,ink,230));txt(page!,font,r.gender??'—',M+355,y,9,ink,32);txt(page!,font,r.promotion,M+390,y,9,ink,53);txt(page!,font,r.status,M+445,y,8,ink,66);
 y-=height;rule(page!,y+8);
 });
 if(!data.rows.length)txt(page!,font,'Aucun apprenant pour ce filtre.',M,y);
 pdf.getPages().forEach((p,i)=>{rule(p,42);txt(p,font,'SCOLIA Pro Web — Document interne',M,28,8,muted);txt(p,font,'Page '+(i+1)+' / '+pdf.getPageCount(),W-105,28,8,muted);});
 return pdf.save();
}
export async function rosterExcel(data:Roster){
 const wb=new ExcelJS.Workbook();wb.creator='SCOLIA Pro Web';const ws=wb.addWorksheet('Apprenants',{views:[{state:'frozen',ySplit:4}]});
 ws.mergeCells('A1:H1');ws.getCell('A1').value=data.institution;
 ws.mergeCells('A2:H2');ws.getCell('A2').value='Année '+data.year+' — '+data.scope+' — '+data.today;
 ws.addRow(['Effectif',data.rows.length]);ws.addRow(['N°','Code anonyme','Nom','Post-nom','Prénom','Sexe','Promotion','Statut']);
 ws.columns.forEach((col,i)=>{col.width=[8,20,25,25,25,10,15,18][i];});
 ws.getRow(1).font={bold:true,size:16,color:{argb:'FF0B2A6F'}};
 ws.getRow(4).eachCell(cell=>{cell.font={bold:true,color:{argb:'FFFFFFFF'}};cell.fill={type:'pattern',pattern:'solid',fgColor:{argb:'FF0B2A6F'}};});
 data.rows.forEach((r,i)=>ws.addRow([i+1,r.code??'',r.nom,r.postnom,r.prenom,r.gender??'',r.promotion,r.status]));
 ws.autoFilter={from:'A4',to:'H'+Math.max(4,data.rows.length+4)};
 ws.pageSetup={paperSize:9,orientation:'landscape',fitToPage:true,fitToWidth:1,fitToHeight:0,printTitlesRow:'1:4'};
 return new Uint8Array(await wb.xlsx.writeBuffer());
}
export async function receiptPdf(r:any){
 const {pdf,font,bold}=await doc(),s=r.snapshot;pdf.setTitle('Reçu '+r.number);
 const qr=await pdf.embedPng(await QRCode.toBuffer('SCOLIA-RECU:'+r.verification_code,{width:180,margin:2,errorCorrectionLevel:'M'}));
 let page:PDFPage,y:number;
 const header=()=>{
 page=pdf.addPage([W,H]);txt(page,bold,s.institution,M,H-48,14,blue);txt(page,bold,'REÇU DE PAIEMENT',M,H-75,19);
 txt(page,bold,r.number+' — '+r.status,M,H-99,11,r.status==='Annule'?rgb(.7,.1,.1):ink);
 txt(page,font,'Date : '+r.payment_date+'  |  Année : '+s.year,M,H-119,10);
 y=H-145;for(const row of wrap('Apprenant : '+s.learner,font,10,W-2*M)){txt(page,font,row,M,y);y-=15;}
 txt(page,font,'Promotion : '+s.promotion+'  |  Code anonyme : '+(s.anonymous_code??'—'),M,y);y-=19;
 txt(page,font,'Caissier : '+s.cashier+'  |  Mode : '+r.method,M,y);y-=24;
 rule(page,y+12);txt(page,bold,'Rubrique',M,y);txt(page,bold,'Montant',W-155,y);y-=21;
 };
 header();
 for(const allocation of s.allocations){const labels=wrap(allocation.label,font,10,365);if(y-labels.length*14<180)header();
 labels.forEach((label,n)=>txt(page!,font,label,M,y-n*14,10,ink,365));txt(page!,font,allocation.amount+' '+s.symbol,W-155,y,10);y-=Math.max(24,labels.length*14+8);rule(page!,y+8);}
 if(y<220)header();
 txt(page!,bold,'Total : '+r.amount+' '+s.symbol,M,y-8,14);y-=32;
 txt(page!,font,'Solde à l’émission : '+s.balance_after+' '+s.symbol,M,y);y-=22;
 if(r.status==='Annule'){for(const row of wrap('ANNULÉ — '+(r.cancellation_reason??'Motif non renseigné'),bold,10,W-2*M)){if(y<165)header();txt(page!,bold,row,M,y,10,rgb(.7,.1,.1));y-=15;}}
 page!.drawImage(qr,{x:M,y:62,width:82,height:82});txt(page!,font,'Code de contrôle : '+r.verification_code,M+95,119,10);txt(page!,font,'QR : référence du reçu, pas une preuve autonome de validité.',M+95,101,9,muted);
 pdf.getPages().forEach((p,i)=>{rule(p,42);txt(p,font,'SCOLIA Pro Web — Reçu confidentiel',M,28,8,muted);txt(p,font,'Page '+(i+1)+' / '+pdf.getPageCount(),W-105,28,8,muted);});
 return pdf.save();
}
export function download(bytes:Uint8Array,name:string,type:string){
 return new Response(Uint8Array.from(bytes),{headers:{'Content-Type':type,'Content-Disposition':'attachment; filename="'+name+'"','Cache-Control':'private, no-store','X-Content-Type-Options':'nosniff'}});
}
