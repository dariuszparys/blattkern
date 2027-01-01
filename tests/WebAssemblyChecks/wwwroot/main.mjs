// Runs the checks in Node.js, where .NET has the same cryptography as in a browser.
import { writeFileSync } from 'node:fs';
import { dotnet } from './_framework/dotnet.js';

const output = process.argv[2];
if (!output) throw new Error('Supply the path of the PDF to create.');
const { getAssemblyExports, getConfig } = await dotnet.create();
const { Program } = await getAssemblyExports(getConfig().mainAssemblyName);
writeFileSync(output, Program.CreateReport(), { flag: 'wx' });
console.log('Created a PDF/A-3 report with two attachments in WebAssembly.');
