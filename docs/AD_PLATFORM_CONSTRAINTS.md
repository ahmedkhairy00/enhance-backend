# Advertising platforms: what they require, and what an MVP can honestly do

Researched 2026-12-08. Every requirement below is quoted from the platform's own documentation or from the
Egyptian regulator, with the source next to it. Anything not sourced here is marked as a design decision.

## 1. The four constraints that shape the feature

### 1.1 Meta: the category field is mandatory on every campaign call

`special_ad_categories` is required when creating or editing a campaign through the Marketing API. A campaign
that is not in a special category must still send `NONE` or an empty array.

Housing, employment and financial-products audience restrictions (fixed ages 18–65+, all genders, no lookalike
audiences, no postcode targeting, minimum 15 km radius in Europe and 25 km in the US and Canada) apply to
advertisers **based in, or reaching audiences in, the US, Canada or Europe**. Businesses outside those regions
reaching audiences outside them must still pass the field, but may opt out by sending `NONE`.

Source: Meta Marketing API, Special Ad Categories — https://developers.facebook.com/docs/marketing-api/audiences/special-ad-category/

What that means for Egypt: the category field is not optional in our code, but the housing targeting limits do
not bind an Egypt-only campaign. We send the field explicitly, default `NONE`, and expose it per campaign so it
can be set to `HOUSING` for any campaign that reaches those countries.

### 1.2 Meta: reading lead-ad leads is a reviewed permission, not a checkbox

`leads_retrieval` depends on `ads_management`, `ads_read`, `business_management`, `pages_manage_ads`,
`pages_read_engagement`, `pages_show_list` and Ads Management Standard Access, and it is granted only through
App Review with a written use case and a screencast of the flow.

Source: Meta Permissions Reference — https://developers.facebook.com/docs/permissions

What that means: connecting to a client's lead forms is a multi-week approval, per app, not per client. It
cannot be part of a first release that has to work next week.

### 1.3 Google: verification is mandatory and API access changed in September 2026

- Advertiser verification (identity, then business operations) is required; while it is outstanding Google may
  restrict ads. Source: https://support.google.com/adspolicy/answer/9703665
- Developer tokens were sunset on 9 September 2026; access levels are now managed per Google Cloud project.
  Enabling the API grants Test access; Explorer access (production accounts, up to 2,880 operations a day) is
  applied for in the Cloud console and approved automatically in most cases; Basic and Standard access take
  longer. Source: https://developers.google.com/google-ads/api/docs/api-policy/access-levels

What that means: a read-only reporting integration is reachable in days at Explorer level. Anything that
creates campaigns at volume needs Basic or Standard access, and the client still has to pass advertiser
verification themselves.

### 1.4 TikTok: business verification first

Business verification on the developer side requires the business certificate, a government photo ID of the
legal representative and proof of representation. Source: https://developers.tiktok.com/docs/en/verify-your-business

### 1.5 Egypt: property advertising needs an approval reference, and this is current law

- The Supreme Council for Media Regulation, on 15 July 2026, required all media outlets to refuse any
  advertising or promotional material for land, property or projects inside the New Cities Authority's
  jurisdiction unless they verify an approval or statement from the Authority or the competent city agency, or
  that the advertiser is a licensed company.
  Source: https://www.maspero.eg/art-and-culture/2026/07/15/971816/
- The New Cities Authority bans advertising a project's units before the ministerial decree approving the
  project or its subdivision has been issued, and the advertiser must be given that decree.
  Source: https://www.almasdar.com/109774

What that means for the product: an approval reference is not decoration. A project without a stored approval
reference should not be advertisable, and the admin should say why. This is the one rule in this document that
carries legal risk for him and his clients, so it belongs in the data model rather than in a process note.

## 2. Who pays, and where the money must never sit

The ad account and its payment method belong to the advertiser (the developer or the brokerage). We are granted
access to that account through a Business Manager partner request (Meta) or a manager account link (Google);
we never hold the card, and no code path in this platform may create spend. A campaign created through our
admin is created **in the client's account**, billed to the client.

Design decision, recorded here so it is not re-litigated later: the platform stores a campaign's id, budget and
reported spend for reporting only. It has no payment method, no billing settings and no ability to raise a budget.

## 3. What the MVP should do, in order

1. **Now (no approvals needed):** capture leads in our own database from the assistant and the enquiry form,
   with the full conversation attached; export them as CSV for Meta Custom Audiences and Google Customer Match;
   put the Meta pixel, Google tag and TikTok pixel on the site with consent-aware loading; record which campaign
   or platform a lead came from on the lead itself.
2. **Next (days):** Google read-only reporting at Explorer access — spend, impressions, clicks and cost per lead
   per campaign, shown next to the leads we already hold. This needs no app review, only the client's account
   link and their verification.
3. **Then (weeks):** Meta campaign creation and lead-form retrieval, after App Review for `ads_management` and
   `leads_retrieval`. This is the only path that removes double entry for the sales team, and it is the one that
   needs the approval lead time.
4. **Later:** TikTok. Its verification and API surface are the least mature of the three, and its share of
   qualified property leads in Egypt does not justify building it first.

## 4. Data model implications

- `Project.ApprovalReference` (string, nullable) and `Project.ApprovalAuthority` (string, nullable). A project is
  "advertisable" only when both are present; the admin shows the reason when it is not.
- `Lead.Source` already exists; add `CampaignId` and `Platform` so a lead can be traced to a paid campaign.
- A future `AdCampaign` table (platform, external id, project, budget, spend snapshot, last synced at) belongs to
  phase 2 and 3, not to phase 1.

## 5. Open questions for him

- Does he want to run ads from his own agency accounts for clients, or only connect clients' accounts? The
  approval path is the same, but the billing and the responsibility are not.
- Which platforms does he actually sell today? If it is Meta only, phase 3 is enough and Google stays reporting.
