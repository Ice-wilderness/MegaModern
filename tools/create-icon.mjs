import { writeFileSync, mkdirSync } from 'node:fs';
import { deflateSync } from 'node:zlib';
import { fileURLToPath } from 'node:url';
const root = fileURLToPath(new URL('../src/MegaModern.App/Assets/', import.meta.url));
mkdirSync(root, { recursive: true });
const polygon = [[56,176],[56,72],[86,72],[128,132],[170,72],[200,72],[200,176],[171,176],[171,116],[128,175],[85,116],[85,176]];
writeFileSync(root + 'logo.svg', `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 256 256"><rect x="1" y="1" width="254" height="254" rx="56" fill="#1c1d25" stroke="#34323e" stroke-width="2"/><polygon points="${polygon.map(p=>p.join(',')).join(' ')}" fill="#b9a2ff"/></svg>\n`);
function inside(x,y) { let value=false; for(let i=0,j=polygon.length-1;i<polygon.length;j=i++) { const a=polygon[i],b=polygon[j]; if((a[1]>y)!=(b[1]>y)&&x<(b[0]-a[0])*(y-a[1])/(b[1]-a[1])+a[0])value=!value; } return value; }
function crc(b) { let c=0xffffffff; for(const n of b){c^=n;for(let i=0;i<8;i++)c=c&1?(c>>>1)^0xedb88320:c>>>1;}return(c^0xffffffff)>>>0; }
function chunk(type,data) { const t=Buffer.from(type), length=Buffer.alloc(4), checksum=Buffer.alloc(4);length.writeUInt32BE(data.length);checksum.writeUInt32BE(crc(Buffer.concat([t,data])));return Buffer.concat([length,t,data,checksum]); }
function png(size){const bytes=Buffer.alloc((size*4+1)*size);for(let y=0;y<size;y++)for(let x=0;x<size;x++){let r=0,g=0,b=0,a=0;for(let sy=0;sy<4;sy++)for(let sx=0;sx<4;sx++){const px=(x+(sx+.5)/4)*256/size,py=(y+(sy+.5)/4)*256/size;const dx=Math.max(56-px,px-200,0),dy=Math.max(56-py,py-200,0);if(dx*dx+dy*dy<=56*56){const color=inside(px,py)?[185,162,255]:[28,29,37];r+=color[0];g+=color[1];b+=color[2];a++;}}const i=y*(size*4+1)+1+x*4;if(a){bytes[i]=r/a;bytes[i+1]=g/a;bytes[i+2]=b/a;bytes[i+3]=a/16*255;}}const header=Buffer.alloc(13);header.writeUInt32BE(size);header.writeUInt32BE(size,4);header[8]=8;header[9]=6;return Buffer.concat([Buffer.from('89504e470d0a1a0a','hex'),chunk('IHDR',header),chunk('IDAT',deflateSync(bytes)),chunk('IEND',Buffer.alloc(0))]);}
const sizes=[16,24,32,48,64,128,256], images=sizes.map(png), header=Buffer.alloc(6+16*sizes.length);header.writeUInt16LE(1,2);header.writeUInt16LE(sizes.length,4);let offset=header.length;
images.forEach((b,i)=>{const at=6+i*16;header[at]=sizes[i]%256;header[at+1]=sizes[i]%256;header.writeUInt16LE(1,at+4);header.writeUInt16LE(32,at+6);header.writeUInt32LE(b.length,at+8);header.writeUInt32LE(offset,at+12);offset+=b.length;});
writeFileSync(root+'app.ico',Buffer.concat([header,...images]));
console.log('Generated SVG source and seven-size Windows icon.');
