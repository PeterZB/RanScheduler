import * as fs from 'node:fs';

const [exePath, enginePath] = process.argv.slice(2);
if (!exePath || !enginePath) {
  console.error('Usage: node append-engine.mjs <cli-binary> <engine-binary>');
  process.exit(2);
}

const size = fs.statSync(enginePath).size;
const src = fs.openSync(enginePath, 'r');
const dst = fs.openSync(exePath, 'a');
try {
  const chunk = Buffer.alloc(4 * 1024 * 1024);
  let remaining = size;
  while (remaining > 0) {
    const read = fs.readSync(src, chunk, 0, Math.min(chunk.length, remaining), size - remaining);
    if (read <= 0) {
      throw new Error('Unexpected end of engine file');
    }
    fs.writeSync(dst, chunk, 0, read);
    remaining -= read;
  }

  const footer = Buffer.alloc(16);
  footer.writeBigUInt64LE(BigInt(size), 0);
  footer.write('RSENGINE', 8, 'ascii');
  fs.writeSync(dst, footer);
} finally {
  fs.closeSync(src);
  fs.closeSync(dst);
}

console.log(`Appended ${size} engine bytes to ${exePath}`);
