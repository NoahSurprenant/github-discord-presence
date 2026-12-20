// Renders the small icons (assets/icons/*.png) from their SVG sources, 128x128 with a transparent corner, since
// Discord shows a raster image and crops it to a circle. Sources (both MIT, see NOTICE.md):
//   npm pack @primer/octicons devicon, unpack each, then
//   node assets/icons/render.mjs <octicons package dir> <devicon package dir>
// Needs the @resvg/resvg-js package (a self-contained SVG renderer).
import { Resvg } from '@resvg/resvg-js';
import { readFileSync, writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const [octicons, devicon] = process.argv.slice(2);
if (!octicons || !devicon) {
  console.error('usage: node render.mjs <octicons package dir> <devicon package dir>');
  process.exit(2);
}
const out = dirname(fileURLToPath(import.meta.url));

// A white glyph on GitHub's dark grey, or a coloured one (CI): never a plain coloured dot, which reads as Discord's
// online/away/busy status.
const DARK = '#24292f';
const glyph = (name, color = '#ffffff', bg = DARK) => ({ svg: join(octicons, 'build/svg', `${name}-24.svg`), color, bg, scale: 0.56 });
// A language's own logo on white.
const logo = name => ({ svg: join(devicon, 'icons', name, `${name}-original.svg`), bg: '#ffffff', scale: 0.62 });

const ICONS = {
  // Card type
  'card-commit': glyph('git-commit'),
  'card-merge': glyph('git-merge'),
  'card-most-active': glyph('flame', '#ff8c42'),
  // CI result of the latest commit
  'ci-passed': glyph('check', '#3fb950'),
  'ci-failed': glyph('x', '#f85149'),
  'ci-running': glyph('clock', '#d0d7de'),
  // The repository's main language (GitHub's name → devicon's)
  'lang-csharp': logo('csharp'),
  'lang-typescript': logo('typescript'),
  'lang-javascript': logo('javascript'),
  'lang-rust': logo('rust'),
  'lang-shell': logo('bash'),
  'lang-python': logo('python'),
  'lang-go': logo('go'),
  'lang-cplusplus': logo('cplusplus'),
  'lang-c': logo('c'),
  'lang-java': logo('java'),
  'lang-kotlin': logo('kotlin'),
  'lang-swift': logo('swift'),
  'lang-ruby': logo('ruby'),
  'lang-php': logo('php'),
  'lang-lua': logo('lua'),
  'lang-powershell': logo('powershell'),
  'lang-html': logo('html5'),
  'lang-css': logo('css3'),
  'lang-dockerfile': logo('docker'),
  'lang-dart': logo('dart'),
  'lang-plpgsql': logo('postgresql'),
};

for (const [name, icon] of Object.entries(ICONS)) {
  const source = readFileSync(icon.svg, 'utf8');
  // The source's root <svg>, resized into the middle of a 128x128 circle.
  const size = Math.round(128 * icon.scale);
  const at = (128 - size) / 2;
  const inner = source
    .replace(/<\?xml[^>]*>/, '')
    .replace(/<svg\b([^>]*)>/, (_, attrs) =>
      `<svg${attrs.replace(/\s(width|height|x|y)="[^"]*"/g, '')} x="${at}" y="${at}" width="${size}" height="${size}"${icon.color ? ` fill="${icon.color}"` : ''}>`);
  const svg = `<svg xmlns="http://www.w3.org/2000/svg" width="128" height="128" viewBox="0 0 128 128">
    <circle cx="64" cy="64" r="64" fill="${icon.bg}"/>${inner}</svg>`;
  writeFileSync(join(out, `${name}.png`), new Resvg(svg).render().asPng());
  console.log(name);
}
