// Makes the 100% version of an app picture that has the fine Dot matrix fills: node scripts/shots-1x.mjs main
// Run it again whenever src/assets/app/<name>-light.png or -dark.png changes.
// The picture is halved, 2 x 2 pixels into 1. Dots that begin on an odd row would smear into stripes,
// so inside those fills the halving starts one row later and every dot stays one clean pixel.
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';
const astro = createRequire(import.meta.url).resolve('astro'); // sharp comes with Astro
const sharp = createRequire(astro)('sharp');
const dir = fileURLToPath(new URL('../src/assets/app/', import.meta.url));
for (const name of process.argv.slice(2)) for (const theme of ['light', 'dark']) {
  const { data: d, info: { width: w, height: h } } = await sharp(`${dir}${name}-${theme}.png`).ensureAlpha().raw().toBuffer({ resolveWithObject: true });
  const at = (x, y, c) => d[(Math.min(y, h - 1) * w + x) * 4 + c];
  // a row of dots: 2 px on, 2 px off, most of the way along some stretch of 160 px
  const dotted = (y) => { let run = 0; for (let x = 0; x + 3 < w; x += 4) { const on = Math.abs(at(x, y, 2) - at(x + 2, y, 2)), flat = Math.abs(at(x, y, 2) - at(x + 1, y, 2)); run = on > 5 && flat <= 2 ? run + 1 : 0; if (run >= 40) return true; } return false; };
  const dots = Array.from({ length: h }, (_, y) => dotted(y)), late = new Uint8Array(h / 2);
  let odd = 0, even = 0;
  for (let y = 1; y < h; y++) if (dots[y] && !dots[y - 1]) { if (y % 2) { odd++; for (let k = -1; k < 2; k++) late[(y - 1) / 2 + k] = 1; } else even++; }
  const out = Buffer.alloc((w / 2) * (h / 2) * 4);
  for (let y = 0; y < h / 2; y++) for (let x = 0; x < w / 2; x++) for (let c = 0; c < 4; c++) { const a = 2 * y + late[y], b = 2 * x; out[(y * (w / 2) + x) * 4 + c] = Math.round((at(b, a, c) + at(b + 1, a, c) + at(b, a + 1, c) + at(b + 1, a + 1, c)) / 4); }
  await sharp(out, { raw: { width: w / 2, height: h / 2, channels: 4 } }).png({ compressionLevel: 9 }).toFile(`${dir}${name}-${theme}-1x.png`);
  console.log(name, theme, `${w / 2} x ${h / 2}`, `dot rows moved: ${odd}, already straight: ${even}`);
}
