// Independent Node/OpenSSL oracle for protocol crypto. Does not load any application code.
import { createCipheriv, createHash } from 'node:crypto';
import { mkdirSync, writeFileSync } from 'node:fs';
import { join, resolve } from 'node:path';

const output = resolve(process.argv[2] ?? 'artifacts/tests');
mkdirSync(output, { recursive: true });
const key = Buffer.from('00112233445566778899aabbccddeeff', 'hex');
const nonce = Buffer.from('1020304050607080', 'hex');
const b64 = b => b.toString('base64url');
function plain(length) {
  const b = Buffer.alloc(length);
  for (let i = 0; i < length; i++) b[i] = (i * 31 + (i >>> 8) * 7) & 255;
  return b;
}
function cipher(mode, data, iv) {
  const c = createCipheriv('aes-128-' + mode, key, iv);
  c.setAutoPadding(false);
  return Buffer.concat([c.update(data), c.final()]);
}
function meta(data) {
  let folded = Buffer.alloc(16), index = 1;
  for (let pos = 0; pos < data.length;) {
    const size = Math.min(Math.min(index, 8) * 131072, data.length - pos);
    const chunk = Buffer.alloc(Math.ceil(size / 16) * 16);
    data.copy(chunk, 0, pos, pos + size);
    const mac = cipher('cbc', chunk, Buffer.concat([nonce, nonce])).subarray(-16);
    for (let j = 0; j < 16; j++) folded[j] ^= mac[j];
    folded = cipher('ecb', folded, null);
    pos += size; index++;
  }
  const result = Buffer.alloc(8);
  result.writeUInt32BE((folded.readUInt32BE(0) ^ folded.readUInt32BE(4)) >>> 0, 0);
  result.writeUInt32BE((folded.readUInt32BE(8) ^ folded.readUInt32BE(12)) >>> 0, 4);
  return result;
}
const vectors = [];
for (const length of [0, 1, 15, 16, 17, 131071, 131072, 131073, 4718591, 4718592, 4718593, 8388645]) {
  const data = plain(length), mac = meta(data);
  const suffix = Buffer.concat([nonce, mac]), full = Buffer.alloc(32);
  for (let i = 0; i < 16; i++) full[i] = key[i] ^ suffix[i];
  suffix.copy(full, 16);
  const encrypted = cipher('ctr', data, Buffer.concat([nonce, Buffer.alloc(8)]));
  vectors.push({ length, fullKey: b64(full), metaMac: b64(mac), sha256: createHash('sha256').update(data).digest('hex'), encryptedSha256: createHash('sha256').update(encrypted).digest('hex') });
  if (length === 8388645) writeFileSync(join(output, 'encrypted.bin'), encrypted);
}
writeFileSync(join(output, 'vectors.json'), JSON.stringify({ key: b64(key), nonce: b64(nonce), vectors }, null, 2));
console.log(`Generated ${vectors.length} independent crypto vectors and an 8 MiB transport fixture.`);
