# Pricing: what the market pays, and what this platform should charge

Researched 2026-12-08. Prices below are quoted from each vendor's own pricing page or from a dated market
survey, with the source next to the number. The USD conversion uses 54.00 EGP/USD, the rate on 2026-12-08
(exchangerate-api.com), so the USD figures are indicative only and should be set at the day's rate.

## 1. What is being sold

Not a CRM. The sales team keeps whatever CRM it already has. This is the brand's own property platform: the
public site, the content and languages, the assistant that answers "what exists in this location at this
budget", the lead capture with the conversation attached, and the back office that runs all of it. It replaces
a brochure site plus the work of keeping listings in sync by hand, and it makes the paid traffic convert
better. That positioning decides which prices it is compared against.

## 2. Market anchors

**Real estate CRM, Egypt, per user per month (November 2026 survey):**

| Product | Price |
| --- | --- |
| Whispyr AI | free up to 5 users; 80 EGP Growth; 250 EGP Intelligence |
| V Estate | 750 EGP/month for 5 users (~150 per user) |
| SaleMate | 14,000 EGP/year for 5 users (~233 per user/month) |
| Zoho CRM Standard | 700 EGP/month per user, or 490 on annual billing |

A 5-person sales team therefore pays roughly 400 to 3,500 EGP a month for CRM alone.
Source: https://www.whispyrai.com/blogs/ar/real-estate-crm-prices-egypt-2026

**Listing packages, Egypt:** Aqar Ads sells individual listing packages at 149 EGP and 375 EGP per month, and
company packages priced by number of active listings. Source: https://aqarads.com/en/packages/

**What a brokerage already spends:** most Egyptian brokerages pay for more than one portal at once alongside
Facebook and Instagram ads, and a working example in the market uses a 10,000 EGP monthly portal package
producing 50 leads, which is 200 EGP per lead. Source: https://rabetcrm.com/en/blog/egypt-property-portals-comparison

**The international comparison for a website plus CRM:** Follow Up Boss charges $69 per user per month, $499 a
month for 10 users and $1,000 a month for 30. Source: https://www.followupboss.com/pricing/
Luxury Presence sells website plans that include managed ad spend tiers up to $10,000; its plans page does not
publish a single headline price. Source: https://www.luxurypresence.com/plans/

## 3. Recommended structure

Three plans, priced in EGP, annual-first, sold per brand and project rather than per seat.

| Plan | Monthly | Annual (10 months for 12) | Who it is for | Includes |
| --- | --- | --- | --- | --- |
| Starter | 2,900 EGP (~$54) | 29,000 EGP | one developer, one project | one project, 3 staff seats, 2 languages, the assistant, lead capture to email, basic reports |
| Growth | 7,900 EGP (~$146) | 79,000 EGP | a brokerage or a developer with a small portfolio | up to 5 projects, 10 seats, all five languages, roles and per-component permissions, lead routing, ad and source tracking, full reports |
| Scale | 19,900 EGP (~$368) | 199,000 EGP | a developer running several brands | unlimited projects, 30 seats, multi-tenant, API access, campaign reporting, priority support |

**Why these numbers.**
- Starter sits just under a 5-seat Egyptian CRM (400 to 3,500 EGP) plus a portal package, so it reads as
  "the website costs about what the tools cost", not as a new budget line.
- Growth is roughly one portal package plus a CRM, and still a third of what Follow Up Boss charges for ten
  users. It is the plan to sell.
- Scale is priced against a developer's marketing spend, not against software: one project's monthly ad budget
  is larger than this.
- Annual-first matches how this market already buys (SaleMate and V Estate both sell annual contracts) and
  protects against churn while a project is being launched.

**One-off:** 15,000 to 25,000 EGP for brand and content setup, paid before launch. This is where the design work
is paid for, and it filters out buyers who will not commit.

**Add-ons:** extra project 1,500 EGP/month; extra seat 350 EGP/month; an extra language 1,000 EGP/month; ad
management at 15% of spend with a 5,000 EGP monthly minimum; WhatsApp assistant setup 8,000 EGP one-off.

## 4. Rules to hold

- **No per-lead pricing.** It puts the product in the same comparison as the portals, where a 200 EGP lead is
  the benchmark, and it punishes us for the portal's traffic rather than rewarding our conversion.
- **No free tier.** The CRM vendors give seats away because seats cost them nothing; a branded site with content
  and support does cost money.
- **Do not sell on seats.** At 80 to 250 EGP per user, any per-seat story loses to a CRM vendor. The plan price
  carries the seats.
- **Quote the ROI in leads, not features.** At 3,900 EGP a month, 20 leads is 195 EGP a lead, which is the same
  as the portal benchmark and those leads arrive with a budget, a location and a conversation attached.

## 5. Open questions for him

- Is he selling to developers (project launches, one big contract) or to brokerages (steady monthly)? The plans
  above are built for both, but the sales motion and the setup fee are not the same.
- Does he want to include ad spend management at all in year one, given the platform approvals described in
  `AD_PLATFORM_CONSTRAINTS.md`?
- Should the assistant be a paid add-on on Starter, or included everywhere so every plan demos the same way?
