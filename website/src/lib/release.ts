import saved from './releases.json';

export interface Asset { name: string; size: number; url: string; sha256: string }
export interface Release { version: string; date: string; page: string; notes: string; assets: Asset[] }

const api = 'https://api.github.com/repos/Shadiul/open-download-manager/releases?per_page=100';

/** Turns GitHub's answer into the few things the site shows. */
export const parse = (r: any): Release => ({
  version: String(r.tag_name).replace(/^v/, ''),
  date: r.published_at,
  page: r.html_url,
  notes: String(r.body ?? ''),
  assets: r.assets.map((a: any) => ({ name: a.name, size: a.size, url: a.browser_download_url, sha256: String(a.digest ?? '').replace('sha256:', '') })),
});

export const kinds = { setup: /setup-x64\.exe$/, portable: /portable-x64\.zip$/, edge: /extension-edge\.zip$/, chrome: /extension-chrome\.zip$/ };
export type Kind = keyof typeof kinds;
export const find = (r: Release, kind: Kind) => r.assets.find((a) => kinds[kind].test(a.name));
export const size = (bytes: number) => (bytes < 1048576 ? `${Math.round(bytes / 1024)} KB` : `${Math.round(bytes / 1048576)} MB`);
export const day = (iso: string) => new Date(iso).toLocaleDateString('en-GB', { day: 'numeric', month: 'long', year: 'numeric', timeZone: 'UTC' });

const ask = async (): Promise<Release[]> => {
  const token = process.env.GITHUB_TOKEN; // set in the workflow, so GitHub does not turn the shared build machine away
  const res = await fetch(api, { headers: { accept: 'application/vnd.github+json', ...(token && { authorization: `Bearer ${token}` }) }, signal: AbortSignal.timeout(8000) });
  if (!res.ok) throw new Error(String(res.status));
  return (await res.json()).filter((r: any) => !r.draft && !r.prerelease).map(parse);
};

let once: Promise<Release[]> | undefined;
/** Every published release, newest first: asked from GitHub while building, or the saved copy if it cannot be reached. */
export const releases = () => (once ??= ask().catch(() => saved as Release[]));
export const newest = async () => (await releases())[0];
