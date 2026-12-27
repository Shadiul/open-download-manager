// What changed in each release, sorted into New, Improved and Fixed.
// Read from docs/release-notes/<version>.md; then src/notes (releases from before those files); then the text on GitHub.
import type { Release } from './release';

const text = (files: Record<string, unknown>) => Object.fromEntries(Object.entries(files).map(([p, t]) => [p.split('/').pop()!.replace('.md', ''), t as string]));
const repo = text(import.meta.glob('../../../docs/release-notes/*.md', { query: '?raw', import: 'default', eager: true }));
const own = text(import.meta.glob('../notes/*.md', { query: '?raw', import: 'default', eager: true }));

const kinds = ['New', 'Improved', 'Fixed'] as const;
export type Kind = (typeof kinds)[number];
export interface Notes { sum?: string; groups: { kind: Kind; items: string[] }[] }

const html = (s: string) => s.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/\*\*(.+?)\*\*/g, '<b>$1</b>').replace(/`(.+?)`/g, '<code>$1</code>');
const sentence = (s: string) => s[0].toUpperCase() + s.slice(1).replace(/\.?$/, '.');

export const notes = (r: Release): Notes => {
  const all: Record<Kind, string[]> = { New: [], Improved: [], Fixed: [] };
  let sum: string | undefined, under: Kind | undefined, off = false;
  const src = repo[r.version] ?? own[r.version] ?? r.notes.replace(/## Install[\s\S]*?(?=\n## |$)/, '');
  const extra = own[r.version];
  if (extra && !/^\s*#|^- /.test(extra)) sum = extra.split('\n')[0].trim();
  for (const line of src.split(/\r?\n/)) {
    const head = line.match(/^#+\s*(.+)/);
    if (head) { under = kinds.find((k) => head[1].trim().startsWith(k)); off = /install|contributors/i.test(head[1]); continue; }
    if (off || !/^[-*] /.test(line) || /by @\S+ in https/.test(line)) continue;
    const item = line.slice(2).trim();
    if (under) all[under].push(html(item));
    else if (/^\*\*Fix/.test(item)) all.Fixed.push(...item.replace(/^\*\*.*?\*\*\s*/, '').split('; ').map(sentence).map(html));
    else all[/redesigned|shorter|smaller|faster|clearer/i.test(item.slice(0, 60)) ? 'Improved' : 'New'].push(html(item));
  }
  return { sum, groups: kinds.filter((k) => all[k].length).map((kind) => ({ kind, items: all[kind] })) };
};
