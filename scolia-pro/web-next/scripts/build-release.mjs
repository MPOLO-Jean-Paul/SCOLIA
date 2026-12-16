import {randomBytes} from 'node:crypto';
import {writeFileSync} from 'node:fs';
// Identifies the actual compilation, without exposing environment variables or credentials.
const release=randomBytes(8).toString('hex');
writeFileSync(new URL('../lib/release.ts',import.meta.url),'export const releaseId='+JSON.stringify(release)+';\n');
