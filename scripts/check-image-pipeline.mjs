#!/usr/bin/env node
/**
 * The image pipeline, through the real API: a real photo must come out as resized WebP renditions, and a
 * file that only claims to be an image must be refused before anything is stored.
 *
 * Usage: node scripts/check-image-pipeline.mjs <apiUrl> <photo.jpg> <photo.tiff>
 * The photo is any real JPEG and the TIFF any real TIFF; both are uploaded and then deleted again.
 */
import { readFileSync } from 'node:fs';

const apiUrl = process.argv[2] ?? 'http://localhost:5080';
const photoPath = process.argv[3];
const tiffPath = process.argv[4];
const email = process.env.ENHANCE_ADMIN_EMAIL ?? 'admin@enhance.local';
const password = process.env.ENHANCE_ADMIN_PASSWORD ?? 'Enhance2026!';
const tenant = process.env.ENHANCE_TENANT ?? 'enhance';

const failures = [];
const check = (name, ok, detail = '') => {
  if (!ok) failures.push(`${name}${detail ? ': ' + detail : ''}`);
  console.log(`${ok ? 'ok  ' : 'FAIL'} ${name}${detail ? ' - ' + detail : ''}`);
};

const session = await fetch(`${apiUrl}/api/auth/login`, {
  method: 'POST',
  headers: { 'Content-Type': 'application/json', 'X-Tenant': tenant },
  body: JSON.stringify({ email, password })
}).then(r => r.json());
if (!session.token) { console.error('login failed'); process.exit(1); }

const headers = { 'X-Tenant': tenant, Authorization: `Bearer ${session.token}` };
const api = path => fetch(apiUrl + path, { headers }).then(r => r.json());

const projects = await api('/api/admin/projects');
const project = (Array.isArray(projects) ? projects : projects.items ?? [])[0];
if (!project) { console.error('no project to attach media to'); process.exit(1); }
const before = (await api(`/api/admin/media?projectId=${project.id}`)).total;

const upload = async (bytes, fileName, contentType) => {
  const form = new FormData();
  form.append('file', new Blob([bytes], { type: contentType }), fileName);
  form.append('projectId', project.id);
  const response = await fetch(`${apiUrl}/api/admin/media`, { method: 'POST', headers, body: form });
  return { status: response.status, body: await response.json().catch(() => ({})) };
};

const created = [];
try {
  if (!photoPath) { console.error('give a real JPEG path as the second argument'); process.exit(1); }

  const photo = await upload(readFileSync(photoPath), 'photo.jpg', 'image/jpeg');
  created.push(photo.body.id);
  check('a real photo uploads', photo.status === 200 && photo.body.status === 'ready', `status ${photo.status} ${JSON.stringify(photo.body.error ?? '')}`);
  check('the stored original is WebP', String(photo.body.url ?? '').endsWith('/original.webp'), photo.body.url);
  const labels = (photo.body.variants ?? []).map(v => v.label).sort().join(',');
  check('five renditions, same labels as before', labels === 'card,full,hero,thumb,wide', labels);
  check('the photo keeps its size', photo.body.width > 0 && photo.body.height > 0, `${photo.body.width}x${photo.body.height}`);
  check('a tiny placeholder is generated', String(photo.body.lqip ?? '').startsWith('data:image/webp;base64,'));

  const stored = Buffer.from(await fetch(photo.body.url).then(r => r.arrayBuffer()));
  check('the stored bytes really are WebP', stored.subarray(0, 4).toString('ascii') === 'RIFF' && stored.subarray(8, 12).toString('ascii') === 'WEBP', stored.subarray(0, 12).toString('ascii'));

  if (tiffPath) {
    const tiff = await upload(readFileSync(tiffPath), 'photo.tiff', 'image/tiff');
    created.push(tiff.body.id);
    check('a TIFF still uploads (format coverage kept)', tiff.status === 200 && tiff.body.status === 'ready', `status ${tiff.status} ${JSON.stringify(tiff.body.error ?? '')}`);
  }

  const renamedText = await upload(Buffer.from('this is not an image, whatever the name says\n'), 'fake.png', 'image/png');
  check('a renamed text file is refused', renamedText.status === 400, `status ${renamedText.status}`);
  check('refusal keeps the old wording', /not a supported image or video, whatever its name says/.test(JSON.stringify(renamedText.body)), JSON.stringify(renamedText.body.detail ?? ''));

  const gifBytes = Buffer.from('R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7', 'base64');
  const lyingGif = await upload(gifBytes, 'not-really.png', 'image/png');
  check('a GIF claiming to be a PNG is refused', lyingGif.status === 400, `status ${lyingGif.status}`);
  check('the refusal names what the bytes are', /claims to be image\/png but its content is image\/gif/.test(JSON.stringify(lyingGif.body)), JSON.stringify(lyingGif.body.detail ?? ''));
} finally {
  for (const id of created.filter(Boolean)) {
    await fetch(`${apiUrl}/api/admin/media/${id}`, { method: 'DELETE', headers });
  }
  const left = (await api(`/api/admin/media?projectId=${project.id}`)).total;
  check('cleanup leaves the project as found', left === before, `${left} left, ${before} before`);
}

if (failures.length) { console.error(`\n${failures.length} failed:\n- ${failures.join('\n- ')}`); process.exit(1); }
console.log('\nimage pipeline: ok');
