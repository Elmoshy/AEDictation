import { GIFEncoder, quantize, applyPalette } from 'gifenc';
import { readFileSync, writeFileSync, readdirSync } from 'fs';
import { PNG } from 'pngjs';

const dir = process.argv[2] ?? 'frames';
const out = process.argv[3] ?? 'docs/demo.gif';
const DELAY = 40;
const frames = readdirSync(dir).filter(f => f.endsWith('.png')).sort();
if (!frames.length) { console.error('No frames in ' + dir); process.exit(1); }
const gif = GIFEncoder();
for (const f of frames) {
  const png = PNG.sync.read(readFileSync(`${dir}/${f}`));
  const palette = quantize(png.data, 256);
  const indexed = applyPalette(png.data, palette);
  gif.writeFrame(indexed, png.width, png.height, { palette, delay: DELAY });
}
gif.finish();
writeFileSync(out, gif.bytes());
console.log(`Wrote ${out} (${frames.length} frames)`);
