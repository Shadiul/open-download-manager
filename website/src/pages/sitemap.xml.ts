import type { APIRoute } from 'astro';
import { url } from '../lib/site';

export const GET: APIRoute = ({ site }) => {
  const pages = ['', 'download/', 'changelog/'].map((p) => `  <url><loc>${new URL(url(p), site)}</loc></url>`);
  return new Response(`<?xml version="1.0" encoding="UTF-8"?>\n<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">\n${pages.join('\n')}\n</urlset>\n`, { headers: { 'content-type': 'application/xml' } });
};
