import sharp from 'sharp';
import {writeFile} from 'node:fs/promises';
const dir='design-captures/parity';
for(let page=1;page<=2;page++){
 const native=await sharp(dir+'/native-'+page+'.png').removeAlpha().raw().toBuffer({resolveWithObject:true});
 const web=await sharp(dir+'/web-'+page+'.png').removeAlpha().raw().toBuffer({resolveWithObject:true});
 // Keep both at the same rasterization scale. Crop only a possible 1px paper-edge difference.
 const w=Math.min(native.info.width,web.info.width),h=Math.min(native.info.height,web.info.height);
 const raw=async name=>sharp(dir+'/'+name+'-'+page+'.png').extract({left:0,top:0,width:w,height:h}).removeAlpha().raw().toBuffer();
 const a=await raw('native'),b=await raw('web'),diff=Buffer.alloc(a.length);
 let changed=0,ink=0;
 for(let i=0;i<a.length;i+=3){let different=false;const visible=Math.min(a[i],a[i+1],a[i+2],b[i],b[i+1],b[i+2])<245;if(visible)ink++;for(let j=0;j<3;j++){const delta=Math.abs(a[i+j]-b[i+j]);if(delta>25)different=true;diff[i+j]=255-delta;}if(different)changed++;}
 const png=await sharp(diff,{raw:{width:w,height:h,channels:3}}).png().toBuffer();
 const left=await sharp(a,{raw:{width:w,height:h,channels:3}}).png().toBuffer(),right=await sharp(b,{raw:{width:w,height:h,channels:3}}).png().toBuffer();
 await sharp({create:{width:3*w+24,height:h,channels:3,background:'#dddddd'}}).composite([{input:left,left:0,top:0},{input:right,left:w+12,top:0},{input:png,left:2*w+24,top:0}]).png().toFile(dir+'/comparaison-'+page+'.png');
 await writeFile(dir+'/mesures-'+page+'.txt','De gauche à droite : PDF natif, PDF Web, différences.\nPixels avec écart >25 : '+changed+' / '+(w*h)+'\nPixels contenant une marque : '+ink+'\nCes mesures ne prouvent pas une identité graphique : la typographie, les QR et le moteur de rendu diffèrent.\n');
}
