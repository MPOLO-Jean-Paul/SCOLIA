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
 let page:PDFPage,y=0;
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
 page!.drawImage(qr,{x:M,y:62,width:82,height:82});txt(page!,font,'Code de contrôle : '+r.verification_code,M+95,119,10);txt(page!,font,'Vérifier le code dans SCOLIA — rubrique Vérification.',M+95,101,9,muted);
 pdf.getPages().forEach((p,i)=>{rule(p,42);txt(p,font,'SCOLIA Pro Web — Reçu confidentiel',M,28,8,muted);txt(p,font,'Page '+(i+1)+' / '+pdf.getPageCount(),W-105,28,8,muted);});
 return pdf.save();
}
export function download(bytes:Uint8Array,name:string,type:string){
 return new Response(Uint8Array.from(bytes),{headers:{'Content-Type':type,'Content-Disposition':'attachment; filename="'+name+'"','Cache-Control':'private, no-store','X-Content-Type-Options':'nosniff'}});
}

const bands:Record<string,number[]>={TLM1:[0,.41,.71],ACC1:[.96,.81,.08],ACC2:[.51,.32,.71],ACC3:[.72,.89,.47],INF1:[.54,.81,.94],INF2:[.95,.71,.78],INF3:[.31,.60,.45]};
function band(code:string){const b=bands[code]??[.75,.80,.88];return rgb(b[0],b[1],b[2]);}
export async function examCardsPdf(cards:{code:string;snapshot:any}[]){
 const {pdf,font,bold}=await doc();pdf.setTitle('Cartes d’accès aux examens');
 // 2 columns x 4 rows; 92 x 63 mm, cut gaps and outer margins on A4.
 const mm=72/25.4,cw=92*mm,ch=63*mm,gapX=6*mm,gapY=7*mm,left=(W-2*cw-gapX)/2,top=(H-4*ch-3*gapY)/2;
 let page:PDFPage;
 for(const [index,card] of cards.entries()){
  if(index%8===0)page=pdf.addPage([W,H]);
  const slot=index%8,x=left+(slot%2)*(cw+gapX),y=H-top-(Math.floor(slot/2)+1)*ch-Math.floor(slot/2)*gapY,s=card.snapshot;
  page!.drawRectangle({x,y,width:cw,height:ch,borderWidth:.7,borderColor:blue,color:rgb(1,1,1)});
  page!.drawRectangle({x:x+.5,y:y+ch-35,width:cw-1,height:34,color:rgb(.94,.96,.98)});
  txt(page!,bold,s.institution,x+9,y+ch-14,9,blue,cw-18);
  txt(page!,bold,'CARTE D’ACCÈS AUX EXAMENS',x+9,y+ch-27,10,ink,cw-18);
  txt(page!,bold,'SESSION : '+s.session,x+9,y+ch-49,11,ink,cw-18);
  txt(page!,font,'Année : '+s.year,x+9,y+ch-63,8,muted,cw-18);
  const names=[s.nom,s.postnom,s.prenom];
  names.forEach((n,k)=>{const value=String(n);bold.encodeText(value);let size=10;while(size>6&&bold.widthOfTextAtSize(value,size)>cw-90)size-=.5;if(bold.widthOfTextAtSize(value,size)>cw-90)throw Error('Identity too long');page!.drawText(value,{x:x+9,y:y+ch-80-k*13,font:bold,size,color:ink});});
  txt(page!,bold,'Code : '+s.anonymous_code,x+9,y+39,10,ink,cw-92);
  const matrix=QRCode.create('SCOLIA-EXAM:'+card.code,{errorCorrectionLevel:'M'}).modules;
  const size=59,unit=size/(matrix.size+8),qx=x+cw-70,qy=y+24;
  page!.drawRectangle({x:qx,y:qy,width:size,height:size,color:rgb(1,1,1)});
  for(let row=0;row<matrix.size;row++)for(let col=0;col<matrix.size;col++)if(matrix.get(row,col))page!.drawRectangle({x:qx+(col+4)*unit,y:qy+(matrix.size-row+3)*unit,width:unit+.01,height:unit+.01,color:rgb(0,0,0)});
  page!.drawRectangle({x:x+.5,y:y+.5,width:cw-1,height:18,color:band(s.promotion)});
  txt(page!,bold,s.promotion+'  |  '+s.starts_on+' – '+s.ends_on,x+9,y+6,9,ink,cw-18);
 }
 return pdf.save();
}

export async function academicPdf(data:import('./academic-documents').AcademicDocument,individual:boolean){
 const {pdf,font,bold}=await doc(),{promo,rows}=data;
 const title=individual?(promo.kind==='ESU'?'RELEVÉ DE NOTES ET CRÉDITS':'BULLETIN DE RÉSULTATS'):'PROCÈS-VERBAL DE DÉLIBÉRATION';
 pdf.setTitle(title);
 let page:PDFPage,y=0;
 const header=()=>{
  page=pdf.addPage([W,H]);txt(page,bold,promo.institution,M,H-48,14,blue);
  txt(page,bold,title,M,H-74,17);txt(page,font,promo.code+' — '+promo.name+'  |  '+promo.year+'  |  '+data.period,M,H-95,10);
  txt(page,font,'Résultats clôturés le '+String(data.closedAt??'').slice(0,10)+(data.revision?' — Révision '+data.revision:''),M,H-112,9,muted);
  y=H-140;rule(page,y+10);
 };
 const paragraph=(value:unknown,weight=font,size=10)=>{
  for(const row of wrap(value,weight,size,W-2*M)){if(y<70)header();txt(page!,weight,row,M,y,size);y-=size+5;}
 };
 const tableRow=(values:unknown[],widths:number[],weight=font)=>{
  const cells=values.map((v,k)=>wrap(v,weight,9,widths[k]-8));
  const height=Math.max(...cells.map(c=>c.length))*12+10;
  if(y-height<65)header();
  let x=M;cells.forEach((cell,k)=>{cell.forEach((v,n)=>txt(page!,weight,v,x+4,y-n*12,9,ink,widths[k]-8));x+=widths[k];});y-=height;rule(page!,y+8);
 };
 const value=(r:any)=>promo.kind==='ESU'?String(r.earned)+' / '+String(r.planned)+' crédits':String(r.points)+' / '+String(r.max)+' — '+String(r.percent)+' %';
 const outcome=(r:any)=>r.final??r.decision??r.outcome??'—';
 header();
 if(individual){
  const r=rows[0];paragraph('Identité : '+(r.identity??'Non archivée dans cet instantané'),bold,12);
  paragraph('Code anonyme : '+(r.anonymous_code??'Non attribué'));y-=8;
  if(promo.kind==='ESU'){
   tableRow(['UE / semestre','Note /20','Crédits','Validation'],[270,80,70,90],bold);
   for(const u of r.units??[])tableRow([u.code+' — '+u.name+' ('+u.semester+')',u.average??'—',u.credits,u.acquired?'Acquise':'Non acquise'],[270,80,70,90]);
   paragraph('Moyenne annuelle : '+(r.average??'—')+' / 20');paragraph('Crédits S1 : '+r.s1+' / 30 — S2 : '+r.s2+' / 30');paragraph('Crédits non acquis à la clôture : '+r.debt);
  }else{
   const details=promo.kind==='EPST'?r.subjects:r.courses;
   if(Array.isArray(details)&&details.length){
    tableRow([promo.kind==='EPST'?'Branche':'Cours','Points','Maxima'],[350,80,80],bold);
    for(const u of details)tableRow([(u.code?u.code+' — ':'')+u.name,u.points??'—',u.max],[350,80,80]);
   }else paragraph('Détail des cotes non archivé : cet ancien instantané contient uniquement les totaux.');
   if(promo.kind==='EPST'&&Array.isArray(r.repechage)&&r.repechage.length){
    paragraph('Repêchage — notes distinctes des résultats initiaux',bold);
    for(const m of r.repechage)paragraph((details?.find((u:any)=>u.id===m.subject_id)?.name??'Branche non archivée')+' : '+m.score+' / '+m.max_score);
   }
   paragraph('Rang : '+(r.rank??'—')+'  |  Échecs initiaux : '+(r.failed??'—')+(r.mention?'  |  Mention : '+r.mention:''));
  }
  y-=10;paragraph('Résultat : '+value(r),bold,12);paragraph('Décision : '+outcome(r),bold,12);
  if(r.jury_reason)paragraph('Motif du jury : '+r.jury_reason);
 }else{
  paragraph('Effectif délibéré : '+rows.length,bold);if(data.president)paragraph('Président du jury : '+data.president);
  const cols=[45,115,185,165];tableRow(['N°','Code anonyme','Résultat','Décision'],cols,bold);
  for(const [n,r] of rows.entries())tableRow([n+1,r.anonymous_code??'—',value(r),outcome(r)],cols);
  const counts:Record<string,number>={};for(const r of rows)counts[outcome(r)]=(counts[outcome(r)]??0)+1;
  y-=8;for(const [label,count] of Object.entries(counts))paragraph(label+' : '+count);
  if(data.notes)paragraph('Observations du jury : '+data.notes);
 }
 y-=10;paragraph('Document interne issu de l’instantané de clôture. Signature et cachet de l’établissement requis.',font,9);
 pdf.getPages().forEach((p,i)=>{rule(p,42);txt(p,font,'SCOLIA Pro Web — Confidentiel',M,28,8,muted);txt(p,font,'Page '+(i+1)+' / '+pdf.getPageCount(),W-105,28,8,muted);});
 return pdf.save();
}

export type MonthlyReport={institution:string;year:string;month:string;due:string;today:string;symbol:string;scope:string;rows:{code:string;name:string;promotion:string;amount:string;paid:string;covered:string;remaining:string;status:string;receipt:string}[]};
export async function monthlyPdf(data:MonthlyReport){
 const {pdf,font,bold}=await doc();pdf.setTitle('Suivi mensuel des paiements');
 const pw=H,ph=W,widths=[70,190,60,75,75,75,75,80,57],labels=['Code','Nom complet','Promotion','Attendu','Payé','Couvert','Reste','État','Dernier reçu'];
 let page:PDFPage,y=0;
 function row(values:unknown[],header=false){const weight=header?bold:font,cells=values.map((v,k)=>wrap(v,weight,8,widths[k]-8)),height=Math.max(...cells.map(c=>c.length))*11+9;
 if(!header&&y-height<52)head();
 let x=M;for(const [k,cell] of cells.entries()){cell.forEach((t,n)=>txt(page!,weight,t,x+4,y-n*11,8,ink,widths[k]-8));x+=widths[k];}y-=height;page!.drawLine({start:{x:M,y:y+6},end:{x:pw-M,y:y+6},color:line,thickness:.5});}
 function head(){page=pdf.addPage([pw,ph]);txt(page,bold,data.institution,M,ph-40,13,blue,pw-2*M);txt(page,bold,'SUIVI MENSUEL DES PAIEMENTS',M,ph-62,16,ink,pw-2*M);txt(page,font,data.year+' | '+data.month+' | Échéance : '+data.due+' | Devise : '+data.symbol,M,ph-83,10,ink,pw-2*M);y=ph-101;for(const t of wrap(data.scope,font,9,pw-2*M)){txt(page,font,t,M,y,9,muted,pw-2*M);y-=12;}txt(page,font,'Effectif filtré : '+data.rows.length+' | Édité le '+data.today,M,y,9,muted,pw-2*M);y-=20;row(labels,true);}
 head();for(const r of data.rows)row([r.code,r.name,r.promotion,r.amount,r.paid,r.covered,r.remaining,r.status,r.receipt]);if(!data.rows.length)txt(page!,font,'Aucun résultat.',M,y);
 pdf.getPages().forEach((p,n)=>{txt(p,font,'SCOLIA Pro Web — Document confidentiel',M,25,8,muted,400);txt(p,font,'Page '+(n+1)+' / '+pdf.getPageCount(),pw-115,25,8,muted,90);});return pdf.save();
}
export async function monthlyExcel(data:MonthlyReport){
 const wb=new ExcelJS.Workbook();wb.creator='SCOLIA Pro Web';const ws=wb.addWorksheet('Suivi mensuel',{views:[{state:'frozen',ySplit:4}]});
 ws.mergeCells('A1:J1');ws.getCell('A1').value=data.institution;ws.getRow(1).font={bold:true,size:16};
 ws.mergeCells('A2:J2');ws.getCell('A2').value=data.year+' | '+data.month+' | '+data.scope;
 ws.addRow(['Échéance',data.due,'Devise',data.symbol,'Effectif filtré',data.rows.length,'Édité le',data.today]);
 ws.addRow(['N°','Code','Nom complet','Promotion','Attendu','Payé','Couvert','Reste','État','Dernier reçu']);
 ws.columns.forEach((col,k)=>{col.width=[8,18,36,15,18,18,18,18,23,23][k];});
 ws.getRow(4).eachCell(cell=>{cell.font={bold:true,color:{argb:'FFFFFFFF'}};cell.fill={type:'pattern',pattern:'solid',fgColor:{argb:'FF0B2A6F'}};});
 const numeric=(v:string)=>/^\d{1,12}\.\d{2}$/.test(v)?Number(v):v;
 data.rows.forEach((r,n)=>{const row=ws.addRow([n+1,r.code,r.name,r.promotion,numeric(r.amount),numeric(r.paid),numeric(r.covered),numeric(r.remaining),r.status,r.receipt]);for(let k=5;k<=8;k++)row.getCell(k).numFmt='#,##0.00';});
 ws.autoFilter={from:'A4',to:'J'+Math.max(4,4+data.rows.length)};ws.pageSetup={paperSize:9,orientation:'landscape',fitToPage:true,fitToWidth:1,fitToHeight:0,printTitlesRow:'1:4'};
 return new Uint8Array(await wb.xlsx.writeBuffer());
}
