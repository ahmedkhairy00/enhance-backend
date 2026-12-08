# Sales assistant backend: what was built and how it was proven

Date: 2026-12-08. Run against a fresh SQLite database (schema recreated, seed re-run).

## Built

1. Project ownership: `Project.OwnerId` / `Owner`. The seed gives Aurora Residences and Marina Heights
   to Omar Fahmy, and deliberately leaves The Grove without an owner so the fallback is visible.
2. Routing order in `LeadRoutingService`: project owner, then the advisor on the individual unit, then
   the least loaded salesperson. A new setting, `Routing:AssignToLeastLoadedWhenUnowned` (default true),
   keeps today's behaviour for unowned leads; set it to false and they stay in the unassigned pool.
3. `GET /api/match?location=&budget=&beds=&readiness=` returns the locations that exist with their
   price ranges, up to three units that fit the budget (within 5%), and when nothing fits, the nearest
   unit plus how far above or below the budget it sits. Anonymous, because the site assistant is public.
4. `Lead` gains `ProjectId` and `AssistantContextJson`. `POST /api/leads` accepts `projectId` and an
   `assistantContext` object (budget, currency, location, beds, readiness, preferred unit, transcript),
   validates it with the shared rule set, stores it, and returns it in the admin lead list.
5. The owner's email now carries the conversation: budget, location, bedrooms, what they want, the unit
   discussed, and the transcript lines.

## Proven with curl and the database

- Match with a fit: `GET /api/match?location=New Cairo&budget=12000000` returned the ranges for Sheikh
  Zayed (3 units, 5.3M to 18.5M), New Cairo (2, 9.75M to 12.9M) and Cairo (1, 24M), and one fitting unit,
  Hyde Park Duplex at 9.75M in Aurora Residences, owned by Omar Fahmy.
- Match with nothing that fits: `budget=4000000` in New Cairo returns no matches, the nearest unit and
  the percentage gap, and a note saying nothing in the selection exists right now.
- Out-of-range budget: `GET /api/match?budget=5` returns 400 with
  `{"errors":{"budget":["budget must be between 100000 and 500000000."]}}`.
- Project routing: an enquiry on the Hyde Park Duplex (Aurora, owned by Omar) came back with
  `owner: Omar Fahmy`, and the stored lead reads `routingReason: Owner of the project`. The unit's own
  advisor is Sara, so the project owner genuinely won.
- Fallback: an enquiry on Palm Hills Villa (The Grove, no owner) came back with `owner: Sara Mansour`
  and `routingReason: Advisor on the property`.
- Assistant context stored and returned: the admin lead list shows
  `assistantContext: {budget: 12000000, currency: EGP, location: New Cairo, beds: 3, readiness: ready,
  preferredPropertyTitle: Hyde Park Duplex, transcript: [...]}`.
- Bad context rejected: `assistantContext.budget = 5` returns 400
  `{"errors":{"assistantContext.budget":["assistantContext.budget must be between 100000 and 500000000."]}}`.
- Owner email: `outbox/20261208-035707-omar@enhance.local.eml` contains the rows
  "Budget 12000000 EGP", "Looking in New Cairo", and "Conversation visitor: looking in New Cairo ...".

## Defaults chosen where the behaviour was his call

- Unowned project: still assigned to the least loaded salesperson (unchanged behaviour), switchable by
  setting `Routing:AssignToLeastLoadedWhenUnowned` to false.
- Budget tolerance: a unit within 5% above the stated budget counts as a fit; anything further is only
  offered as the nearest alternative, with the gap named.
- Match count: three units at most, ordered by price closest to the budget.

## Not built yet

The assistant UI itself (the conversation), and the viewing-booking question that is waiting on him.
