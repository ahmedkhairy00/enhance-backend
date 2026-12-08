# Storing media in Cloudflare R2

Decided 8 Dec 2026: R2 on the free tier holds images **and** video for now. No account exists yet and no keys have
been requested. This document is the shape the code expects; the values arrive from the vault at deploy time.

## How it plugs in

`IStorageService` has two implementations: `LocalStorageService` (files under `Storage:LocalRoot`, served at `/media`)
and `S3StorageService` (any S3-compatible endpoint, through `AWSSDK.S3`). R2 speaks the S3 API, so
`Storage:Provider=S3` plus `Storage:S3:ServiceUrl=https://<account-id>.r2.cloudflarestorage.com` is the whole switch.
Nothing else in the upload path changes:

- bytes are still validated by content, not by extension (`Infrastructure/Media/FileTypeValidator.cs`);
- images are still re-encoded to WebP with five renditions before anything is stored;
- videos are stored exactly as sent (see below);
- keys keep the local layout: `projects/<projectId>/<mediaId>/original.webp`, `.../thumb.webp`, and for video
  `.../original.mp4`. Deleting a media record deletes every object under that key.

## Settings

| Setting | Value for R2 |
| --- | --- |
| `Storage__Provider` | `S3` |
| `Storage__S3__Bucket` | the bucket name, for example `enhance-media` |
| `Storage__S3__ServiceUrl` | `https://<account-id>.r2.cloudflarestorage.com` |
| `Storage__S3__Region` | `auto` |
| `Storage__S3__AccessKey` | the R2 access key id |
| `Storage__S3__SecretKey` | the R2 secret access key |
| `Storage__S3__ForcePathStyle` | `true` |
| `Storage__S3__PublicBaseUrl` | the public base: `https://pub-<hash>.r2.dev` or a custom domain |
| `Storage__PublicBaseUrl` | fallback when the S3 one is empty; also the base for the email logo |

`appsettings.Production.json` already carries that shape with empty values. With `Storage:Provider=S3` the API
**refuses to start** when Bucket, ServiceUrl, AccessKey, SecretKey or a public base URL is missing, and the message
names the empty settings without printing any value.

## The bucket itself (dashboard work, not code)

1. Create the bucket. Location hint: automatic unless he wants the data in the EU.
2. Turn on public access: either the `r2.dev` development URL (fine to start; rate limited, not for heavy traffic) or
   a custom domain on a domain he already owns.
3. Create an R2 API token scoped to Object Read & Write on this bucket only, then copy the access key id and the
   secret access key.
4. Upload `wwwroot/brand/mark.png` as `brand/mark.png` in the bucket so the email logo resolves against the public
   base URL.
5. No CORS rule is needed. Browsers never talk to the bucket: uploads go browser -> API -> R2, and the public URLs are
   plain GETs. A rule is only needed if a direct browser upload feature is built later.

## What this changes about video

`Media:VideoMode` decides how a video upload is treated:

- `Transcode` (the default, and what local development uses) keeps the current behaviour: FFmpeg probes the duration,
  grabs a poster frame, and writes a 720p MP4 rendition.
- `Passthrough` (set in `appsettings.Production.json`) stores the upload byte for byte. Status goes straight to
  `Ready`, and there is no poster, no duration and no rendition. The player uses the original file.

Because nothing runs on the host in passthrough mode, **FFmpeg stops being a reason to pay for MonsterASP Premium**.
The Free plan can host video uploads.

Consequences worth knowing:

- Only MP4 (H.264/AAC) and WebM play in every browser. In passthrough mode `.mov` is rejected with a clear message,
  because Chrome and Firefox cannot play it.
- Nothing is re-compressed. A 190 MB phone video stays 190 MB and costs the visitor that much bandwidth.
  `Media:MaxUploadBytes` (200 MB) is the cap; browser-side compression does not exist yet.
- With no poster frame, the admin media grid shows the video element itself (its first frame) instead of a thumbnail.
- The uploaded file is what visitors download, so the source has to be web-ready before it is uploaded.

Going back to transcoding later is one setting (`Media:VideoMode=Transcode`) plus an FFmpeg binary on the host. The
pipeline itself does not change.

## Size limits and the workspace allowance

- Per file: `Media:MaxUploadBytes` = 200 MB, which is also the Kestrel and multipart limit.
- Per workspace: `Media:WorkspaceQuotaBytes` (8 GB in production) counts originals plus every WebP rendition. An
  upload that would pass the allowance is refused with `409 Conflict` and a message naming the used and allowed
  amounts. R2's free tier is 10 GB-month of storage, so 8 GB leaves room for renditions.
- Validation stays byte-level: magic bytes are sniffed and images are decoded before anything is stored.

## Verified locally (8 Dec 2026)

Run against a local S3-compatible server (moto) with the same settings the API will use for R2:

- image upload: five WebP renditions plus the original stored, public URLs built from the public base, record `ready`
- video upload in passthrough: a single `original.mp4` object, `ready`, no poster, no variants
- stored object metadata: `Content-Type: video/mp4`, `Cache-Control: public, max-age=604800`
- downloading the stored object returns bytes identical to the upload
- `.mov` in passthrough: `400` with the MP4/WebM message
- deleting the media record removes every object from the bucket
- workspace allowance: `409` from both the direct upload and the chunked upload start
- starting with `Provider=S3` and empty settings: refuses to start and names the empty settings

Not verified: a real R2 bucket (no account yet), and Cloudflare's rate limits on `r2.dev`.

## The values the vault has to hold

In the order deployment needs them:

1. R2 account id, which appears inside `ServiceUrl`.
2. Bucket name.
3. Access key id.
4. Secret access key.
5. Public base URL: the `r2.dev` subdomain or the custom domain.

Everything else in the R2 setup is a dashboard click, not a secret.
