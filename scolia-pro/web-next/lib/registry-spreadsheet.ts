import {SaxesParser,type SaxesTagNS} from 'saxes';
import {fromBuffer} from 'yauzl';

export class RegistryImportError extends Error {
  constructor(message: string, readonly status = 400) { super(message); }
}

const tooLarge = () => new RegistryImportError('Classeur trop volumineux. Importez une promotion ou un mois à la fois.',413);
const invalid = () => new RegistryImportError('Classeur Excel illisible.');
const mainNs = 'http://schemas.openxmlformats.org/spreadsheetml/2006/main';
const documentNs = 'http://schemas.openxmlformats.org/officeDocument/2006/relationships';
const packageNs = 'http://schemas.openxmlformats.org/package/2006/relationships';
const worksheetPath = /^xl\/worksheets\/sheet[1-9]\d*\.xml$/;
const workbookPath = 'xl/workbook.xml';
const relationshipsPath = 'xl/_rels/workbook.xml.rels';

function archive(bytes: Buffer): Promise<Map<string,Buffer>> {
  return new Promise((resolve,reject) => {
    fromBuffer(bytes,{lazyEntries:true,validateEntrySizes:true},(err,zip) => {
      if (err || !zip) { reject(invalid()); return; }
      let size = 0;
      const parts = new Map<string,Buffer>();
      const names = new Set<string>();
      function fail(error:RegistryImportError) { zip.close(); reject(error); }
      const corrupt = () => fail(invalid());
      if (zip.entryCount>250) { fail(tooLarge()); return; }
      zip.on('error',corrupt);
      zip.on('end',()=>resolve(parts));
      zip.on('entry',entry=>{
        const name = entry.fileName;
        if (names.has(name) || entry.isEncrypted()) { corrupt(); return; }
        names.add(name);
        size += entry.uncompressedSize;
        if (size>48*1024*1024) { fail(tooLarge()); return; }
        if (name!==workbookPath && name!==relationshipsPath && name!=='xl/sharedStrings.xml' && !worksheetPath.test(name)) {
          zip.readEntry(); return;
        }
        zip.openReadStream(entry,(streamError,stream)=>{
          if (streamError || !stream) { corrupt(); return; }
          const chunks: Buffer[] = [];
          let length = 0;
          stream.on('data',(chunk:Buffer)=>{chunks.push(chunk); length+=chunk.length;});
          stream.on('error',corrupt);
          stream.on('end',()=>{
            parts.set(name,Buffer.concat(chunks,length));
            zip.readEntry();
          });
        });
      });
      zip.readEntry();
    });
  });
}

function attr(node:SaxesTagNS,name:string,namespace='') {
  return Object.values(node.attributes).find(a=>a.local===name && a.uri===namespace)?.value;
}
function xml(bytes:Buffer|undefined,events:(parser:SaxesParser<{xmlns:true}>)=>void) {
  if (!bytes) throw invalid();
  try {
    const parser = new SaxesParser({xmlns:true});
    parser.on('doctype',()=>{throw invalid();});
    events(parser);
    parser.write(new TextDecoder('utf-8',{fatal:true}).decode(bytes)).close();
  } catch(error) {
    if (error instanceof RegistryImportError) throw error;
    throw invalid();
  }
}

type Rows = Map<number,Map<number,string>>;

export async function spreadsheetRows(bytes:Buffer,needed:string[]):Promise<Map<string,Rows>> {
  const parts = await archive(bytes);
  const paths = new Map<string,string>();
  xml(parts.get(relationshipsPath),parser=>parser.on('opentag',node=>{
    if (node.uri!==packageNs || node.local!=='Relationship' || attr(node,'Type')!==documentNs+'/worksheet') return;
    const target = attr(node,'Target')??'';
    const path = target.startsWith('/') ? target.slice(1) : 'xl/'+target;
    const id = attr(node,'Id');
    if (!id || paths.has(id) || !worksheetPath.test(path) || attr(node,'TargetMode')==='External') throw invalid();
    paths.set(id,path);
  }));
  const sheets = new Map<string,string>();
  xml(parts.get(workbookPath),parser=>parser.on('opentag',node=>{
    if (node.uri!==mainNs || node.local!=='sheet') return;
    const name = attr(node,'name');
    const id = attr(node,'id',documentNs);
    if (!name || !id || !paths.has(id) || sheets.has(name)) throw invalid();
    sheets.set(name,paths.get(id)!);
  }));
  const strings:string[] = [];
  if (parts.has('xl/sharedStrings.xml')) {
    let current:string|null = null, inText = false;
    xml(parts.get('xl/sharedStrings.xml'),parser=>{
      parser.on('opentag',node=>{
        if (node.uri!==mainNs) return;
        if (node.local==='si') current = '';
        if (node.local==='t' && current!==null) inText = true;
      });
      const text = (value:string)=>{if (current!==null && inText) current+=value;};
      parser.on('text',text);
      parser.on('cdata',text);
      parser.on('closetag',node=>{
        if (node.uri!==mainNs) return;
        if (node.local==='t') inText = false;
        if (node.local==='si' && current!==null) {strings.push(current);current = null;}
      });
    });
  }
  const tables = new Map<string,Rows>();
  let count = 0;
  for (const name of needed) {
    const path = sheets.get(name);
    if (!path) throw new RegistryImportError(`Feuille ${name} manquante.`);
    const rows:Rows = new Map();
    let current:{row:number;col:number;type:string;value:string}|null = null, inValue = false;
    xml(parts.get(path),parser=>{
      parser.on('opentag',node=>{
        if (node.uri!==mainNs) return;
        if (node.local==='c') {
          const cell = /^([A-Z]{1,3})([1-9]\d{0,6})$/.exec(attr(node,'r')??'');
          if (!cell || current) throw invalid();
          let col = 0;
          for (const letter of cell[1]) col = col*26+letter.charCodeAt(0)-64;
          current = {row:Number(cell[2]),col,type:attr(node,'t')??'',value:''};
          if (++count>450_000) throw tooLarge();
        }
        if (!current) return;
        if (node.local==='f') throw new RegistryImportError(`La feuille ${name} contient une formule. Exportez un nouveau classeur SCOLIA.`);
        if (node.local==='v' || node.local==='t' && current.type==='inlineStr') inValue = true;
      });
      const append = (value:string)=>{if (current && inValue) current.value+=value;};
      parser.on('text',append);
      parser.on('cdata',append);
      parser.on('closetag',node=>{
        if (node.uri!==mainNs || !current) return;
        if (node.local==='v' || node.local==='t') inValue = false;
        if (node.local!=='c') return;
        let {value} = current;
        if (value && current.type==='s') {
          if (!/^\d+$/.test(value) || strings[Number(value)]===undefined) throw invalid();
          value = strings[Number(value)];
        } else if (value && current.type!=='inlineStr' && current.type!=='str') {
          throw new RegistryImportError(`Feuille ${name}, ligne ${current.row} : conservez le format texte du registre.`);
        }
        if (value) {
          const row = rows.get(current.row)??new Map();
          if (row.has(current.col)) throw invalid();
          row.set(current.col,value);
          rows.set(current.row,row);
        }
        current = null;
      });
    });
    tables.set(name, rows);
  }
  return tables;
}
