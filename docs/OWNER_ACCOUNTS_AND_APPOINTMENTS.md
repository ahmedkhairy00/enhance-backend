# Owner accounts, units and appointments

The model for a flat that an owner advertises through several licensed companies at once. This document is in two
halves: the first is written to be read by the product owner, the second is the design as built.

---

## Part 1 — for the product owner

**Two accounts, not one.** Until now the platform had one kind of account: a company. A person who owns a flat is a
different thing. He is not a company, he does not work for one, and he works with several at the same time. So he gets
his own account, verified by his papers — the title deed or the developer's contract, plus his national ID — and it
sits outside every company's workspace. He can sign in, see his flat, set his number, upload his photographs, and talk
to every company he is appointed with. He cannot publish anything. Publishing stays with the licensed company.

**The flat is one record, not one per company.** Three brokers advertising the same flat used to mean three copies and
three prices. Now the flat is registered once, by its owner, and identified by its project, building and unit number —
or, for a flat nobody has a project for, by its address and area. Two owners cannot register the same flat; the second
one is told it is already registered. On that one record the platform can answer the two questions that used to be
unanswerable: who holds this flat, and how many companies are advertising it.

**What a company gets is an appointment.** A dated permission: this company, this flat, from this date to that date,
exclusive or shared, at this commission. It only exists once the owner has approved it, and the approval records who
approved, when, and from which address. When the last day passes the appointment lapses and the page comes down by
itself — nobody has to remember. Both sides are nudged a week before.

**The price belongs to the owner and moves only as a dated event.** The company can ask for a change; it cannot make
one. Every change is recorded with its date, and the public page shows the asking price and the date it last moved.
There is no discount badge anywhere, because there is no discount field on a listing.

**The discount is a private offer, not a price.** The owner enters a percentage himself, chooses seven or fourteen
days, and chooses who may use it — one named broker, or every company he has appointed. It is measured against his
asking price, frozen at the moment he writes it, never against whatever number a company happens to have published. It
does not change the asking price, it does not change the public page, and when it expires it is gone.

**One thing in the brief was wrong, and this is what went in instead.** The first shape let an owner address a
discount to *all appointed brokers*. That is not a private negotiation, it is a price cut with no date on it: every
broker may quote every buyer 10% less, for a fortnight at a time, while the page still says the flat costs what the
owner asked and last changed in March. The market research this design rests on says the opposite of that requirement
— nobody has a discount field because a price change is a dated event and a discount is a private instrument — and it
cuts against the rule that the company may not deviate from the owner's price, because a broker quoting below the
published number is deviating whatever a private offer says.

So **an offer now names the buyer.** The owner discounts one registered enquiry, for the broker who registered that
buyer, for seven or fourteen days. There is no audience to choose and no way to write an offer without a buyer: the
enquiry is a required link in the table and the rules refuse an offer without one. If the owner wants to reach more
than one buyer, he changes his asking price, and the change has a date on it that the public page shows. A buyer can
never be quoted less than the page says without the page having said so first.

---

## Part 2 — the design

### 2.1 The boundary, and why the owner is outside it

The tenant model is one company per workspace, one workspace per person:

- every business row carries `TenantId`;
- a person is an `AppUser` with one `TenantId`, and the email is unique across the platform;
- the token carries a `tenant` claim, and `TenantBindingMiddleware` pins every authenticated request to it;
- every table has one global query filter: `CurrentTenantId == Guid.Empty || TenantId == CurrentTenantId`.

An owner who works with three companies cannot be any of those things. He cannot be an `AppUser` in one of them
without belonging to it, and he cannot be three accounts without the whole point being lost.

**The owner is a platform principal.** His rows carry `OwnerAccountId` and no `TenantId`, his token carries an `owner`
claim and no `tenant` claim, and `TenantBindingMiddleware` refuses an owner token on a workspace route rather than
letting it fall through the "look this id up among the users" path and answer for the wrong reason.

**The owner filters fail closed; the tenant filters fail open.** This is the single most important difference in the
file:

| | with no principal |
|---|---|
| tenant table | widens to every workspace (`CurrentTenantId == Guid.Empty`) |
| owner table | answers nothing (`CurrentOwnerAccountId != Guid.Empty && ...`) |

Fail-open is right for the tenant tables because every authenticated request arrives pinned to a workspace, and the
only tenant-less callers are the platform's own startup code: the seeder, the login handler and the platform console.
The public site is read with no principal at all, so an owner table that widened on an empty owner would publish
every owner's asking price and every private discount to anybody who loaded a page.

**A hole this change had to close.** That same fail-open rule meant the owner — the first principal that is signed in
and has no workspace — would have inherited "every workspace" on all 24 tenant tables. An owner's request would have
read every company's listings. Every tenant filter now reads
`CurrentOwnerAccountId == Guid.Empty && CurrentTenantId == Guid.Empty || TenantId == CurrentTenantId`: the widening
needs the owner to be empty as well, and nothing that worked before changes (in every existing path the owner context
is empty).

### 2.2 Where the boundary strains

1. **Three classes lift the filters, and they are the ones to watch.** `Features/Ownership/CrossBoundary.cs` (a
   company asking about a unit it is appointed to, the exclusivity question, which buyer an offer belongs to),
   `Features/Ownership/ExpirySweep.cs` (a job with no principal that must see every workspace) and one method in
   `PriceBook` (the owner's number reaching the appointed companies' listings). Each is documented, and each returns a
   projection, a number or a boolean — never another party's row. This mirrors the discipline the platform console
   already follows.
2. **`Property.UnitId` is a tenant row pointing at a platform row.** There is deliberately **no navigation property**
   from `Property` to `OwnerUnit`: the unit is filtered to its owner, so a company context would silently read `null`
   through an `Include` and a developer would "fix" it by lifting the filter. Every company read of a unit goes through
   `UnitRegister`, which checks the appointment first.
3. **The price is mirrored into the tenant row.** The public page reads only tenant rows, so `Property.Price` and
   `Property.PriceChangedAt` are a projection of the owner's asking price, stamped when the owner moves his number and
   only on companies holding a live appointment. No company endpoint may write them. This is the price of keeping the
   public read path inside one isolation model; the alternative is a public read that joins a platform table.
4. **Owner photographs cannot use the tenant media pipeline.** `MediaAsset`, `UploadSession` and the WebP variants are
   all tenant-scoped. `UnitPhoto` is a platform-level asset with the same storage fields; the upload pipeline needs a
   second scope (`owners/{ownerAccountId}/units/{unitId}/`) before it can serve it. Not built.
5. **Translations are per tenant.** The owner's unit fields are stored as he typed them. If the platform is to show
   them in five languages it needs a translation row that belongs to no workspace. Not built.

### 2.3 The schema

Platform-level (no `TenantId`):

| table | key columns | invariants |
|---|---|---|
| `OwnerAccounts` | `Email`, `NationalId`, `Status` | one live account per email (filtered unique); usable only when `Status = Verified` |
| `OwnerDocuments` | `OwnerAccountId`, `Kind`, `StorageKey` | deed / developer contract / national ID; reviewed by an operator, not by a workspace |
| `OwnerUnits` | `DedupKey`, `AskingPrice`, `PriceChangedAt` | one live row per `DedupKey` (filtered unique); the dedup key is built once and never rebuilt |
| `UnitPriceEvents` | `UnitId`, `Price`, `Source`, `RecordedAt` | append-only; the unit's price is the projection of the newest row |
| `UnitPriceChangeRequests` | `UnitId`, `RequestedByTenantId`, `ProposedPrice`, `Status` | a broker asks; only the owner's acceptance writes an event |
| `UnitDiscountOffers` | `Percentage`, `ReferencePrice`, `UnitEnquiryId`, `ExpiresAt` | 0.5–50%; exactly 7 or 14 days; reference is the asking price, frozen; **names one registered buyer** (required foreign key, no audience column) |
| `UnitPhotos` | `UnitId`, `StorageKey`, `SortOrder` | the owner's own photographs, not the company's gallery |
| `UnitAppointments` | `UnitId`, `OwnerAccountId`, `CompanyTenantId`, `Mode`, `StartDate`, `EndDate`, `CommissionPercent`, `Status` | one live exclusive appointment per unit (filtered unique index); 1–3 months; at most `MaxCompaniesPerUnit` live companies |
| `AppointmentDecisions` | `AppointmentId`, `Kind`, `Actor`, `ActorOwnerAccountId`, `ActorTenantId`, `IpAddress`, `DecidedAt` | append-only; who, when, from where |
| `UnitEnquiries` | `UnitId`, `BuyerKey`, `CompanyTenantId`, `IsFirstForBuyer`, `LeadOwnerTenantId` | exactly one first enquiry per (unit, buyer), held by a filtered unique index |

Tenant-level, added to existing tables:

- `Properties.UnitId` (nullable) — null means a listing the company wrote about a flat no owner registered. Every
  listing that existed before this change is null and behaves exactly as it did.
- `Properties.PriceChangedAt` (nullable) — what the public page prints.
- `Tenants.LicenceNumber`, `LicenceAuthority`, `LicenceVerifiedAt`, `LicenceVerifiedByUserId`, `LicenceVerifiedNote` —
  what an owner is trusting when he approves an appointment.

Two identifiers decide the market and both are folded, not compared as typed (`Domain/Validation/OwnershipRules.cs`):

- **the unit**: `u:{project}|{building}|{unitNumber}`, or `a:{city}|{district}|{address}|{area}m2` when there is no
  project. Arabic-Indic digits become ASCII, `أ إ آ ٱ` become `ا`, `ى` becomes `ي`, `ة` becomes `ه`, diacritics are
  dropped, the area is rounded to a tenth of a square metre.
- **the buyer**: the phone in international digits with the trunk prefix folded (`01000000000`, `+20 100 000 0000` and
  `00201000000000` are one buyer), or the lower-cased email.

### 2.4 The rules, and where each one is refused

Every refusal is a stable code plus a sentence (`Refusals` in `OwnershipRules.cs`), so a rule that stops being enforced
shows up as a changed answer in a test rather than as silence.

| rule | code |
|---|---|
| an owner must be verified | `owner.notVerified` |
| a unit needs a project/building/number or an address and an area | `unit.needsIdentity` |
| one live registration per flat | `unit.alreadyRegistered` |
| a company may only be appointed if its licence is verified | `company.notVerified` |
| 1–3 months, 0–10% commission | `appointment.term`, `appointment.commission` |
| one live exclusive appointment per unit | `appointment.exclusiveHeld` |
| at most three live companies per unit | `appointment.tooMany` |
| the owner approves, the company withdraws, nobody else does either | `appointment.notYours` |
| a broker may ask for a price and may not make one | `price.companyCannotSetPrice` (no method exists) |
| a discount is 0.5–50%, for 7 or 14 days, against the asking price | `offer.range`, `offer.term` |
| a discount must name a buyer registered on that unit, whose broker still holds a live appointment | `offer.needsBuyer` |
| an enquiry needs a phone or an email to be owned by anyone | `enquiry.needsBuyer` |

Two rules are held by the database and not only by the service, because they are the ones a future endpoint is most
likely to get wrong: the filtered unique index on `UnitAppointments (UnitId) WHERE Mode = 'Exclusive' AND Status =
'Active'`, and the filtered unique index on `UnitEnquiries (UnitId, BuyerKey) WHERE IsFirstForBuyer = 1`. The lead
claim handles losing that race by recording the second enquiry and keeping the first company as the lead owner.

**Liveness is the clock's answer, not the status column's.** `AppointmentClock.IsLive` is what the publish rule, the
offer's buyer, the price mirror and the exclusivity check all ask. The sweep only writes the clock's answer into rows,
so a page cannot stay up because the job has not run yet.

### 2.5 The migration

`20261209203519_OwnershipAndAppointments`. It adds seven nullable columns and ten tables. **No existing row is read,
updated, deleted or seeded, and no column is dropped or narrowed.**

- `Tenants`: five nullable licence columns. Every existing workspace ends up with `LicenceVerifiedAt = NULL`, which
  means *unlicensed*: an owner cannot appoint it. It does **not** affect publishing, and it does not affect the
  appointment of any workspace until one is created. Before owner accounts are switched on, an operator has to verify
  the licences of the companies that should be appointable — that is a business step, and the model refuses rather
  than assuming.
- `Properties`: `UnitId` and `PriceChangedAt`, both null on every existing listing. A null `UnitId` means "a listing
  the company wrote", so every existing listing keeps its own price, keeps publishing exactly as before, and is never
  touched by the price mirror or the sweep.
- Ten new tables, their indexes and one foreign key (`Properties.UnitId → OwnerUnits.Id`, `ON DELETE RESTRICT`).

**What the generator added that I removed.** `dotnet ef` also produced, from the model, the three `Contracts` tables
and three `EmailCampaigns` columns (`Preheader`, `BlocksJson`, `AudienceRole`). Those already exist in every deployed
database: they are created at startup by `Data/SchemaPatches.cs`, and the migration snapshot had never caught up with
them. Left in, the migration would fail on the first database that has them ("table already exists"). I removed those
22 statements, so the migration contains only this change. The snapshot now describes them, so a future migration will
not repeat the mistake. The remaining gap — a fresh SQL Server still gets those objects from `SchemaPatches` rather
than from a migration — is worth its own small task.

### 2.6 What is built, and what is not

Built and tested (49 tests, `tests/Enhance.Api.Tests/Ownership*`):

- the domain and the EF model, with the filters, indexes and foreign keys above;
- the rules (`OwnershipRules.cs`) and the services that enforce them (`UnitRegister`, `PriceBook`, `AppointmentBook`,
  `OfferBook`, `LeadClaimBook`, `ExpirySweep`);
- the boundary tests: an owner reads no company row, a company reads no unit without a live appointment, an owner
  token is refused on a workspace route, the two database-level invariants hold;
- the flow tests: the owner's number reaching exactly the appointed listings, a broker's request not moving anything
  until it is accepted, a discount measured against the asking price and never against a published one, an offer
  refused without a registered buyer, an offer that never reaches the public page (the published price and its change
  date are untouched while the offer is 15% below them), an offer visible only to the broker who registered the buyer,
  an offer stopping on its seventh day, the cap and the exclusive rule, the approval recorded with who/when/from
  where, the first-enquiry-wins rule, and the sweep unpublishing what the clock ended.

Not built, and deliberately so — this is the model, not the surface:

- the owner sign-in (`/api/owner/auth/*`) and the owner claim on a real token. The middleware already refuses an owner
  token on a workspace route; nothing mints one yet.
- the HTTP endpoints and their policies for both sides.
- the owner's photo upload through the media pipeline (§2.2.4).
- a way for an owner to find a company, and for a company to find a unit to ask about. The model answers both
  questions; the marketplace that would use them does not exist.
- the recurring Hangfire job that runs `ExpirySweep`. The sweep is written and tested; it needs registering on the
  schedule the repo already uses for the report job.
