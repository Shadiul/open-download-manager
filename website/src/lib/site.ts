const base = import.meta.env.BASE_URL.replace(/\/?$/, '/');
/** A path inside the site, whatever address it is published under. */
export const url = (path = '') => base + path;

export const repo = 'https://github.com/Shadiul/open-download-manager';
/** The menu, in the header and the footer. */
export const menu = [
  { href: url('#features'), label: 'Features' },
  { href: url('download/'), label: 'Download' },
  { href: url('changelog/'), label: 'Changelog' },
  { href: url('#help'), label: 'Help' },
  { href: repo, label: 'GitHub' },
];
