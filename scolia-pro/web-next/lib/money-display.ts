// PostgreSQL NUMERIC amounts are strings; preserve exact centimes, including large sums.
export function money(value:string|number,symbol:string){
 const raw=String(value);if(!/^-?\d+(\.\d{1,2})?$/.test(raw))throw Error('Invalid monetary amount');
 const neg=raw.startsWith('-'),[whole,part='']=raw.replace(/^-/,'').split('.');
 const n=BigInt(whole),decimal=part.padEnd(2,'0');
 return (neg?'-':'')+new Intl.NumberFormat('fr-FR').format(n)+(decimal!=='00'?','+decimal:'')+' '+symbol;
}
