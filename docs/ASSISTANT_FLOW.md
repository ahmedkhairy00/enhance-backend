# Site sales assistant: the flow

Status: built, in two halves. The conversation itself runs in the front; the backend supplies the stock it answers
from, routes the enquiry to the person who owns the unit, and stores what the assistant gathered with the lead.
Every price, unit and availability figure below comes from the API; the assistant never states a number the backend
did not return.

## What it is

A conversation on the public site, not a form. One question at a time, in the visitor's language
(en, ar, es, de, fr), and it answers only from what the backend holds.

## The conversation, in order

1. Greeting and one question: where are they looking? The options are the locations that actually
   have stock (read from `/api/properties` and `/api/projects`, not a hardcoded list). Free text is
   matched against city, district and project names.
2. Budget: one question, with the range that exists for that location shown as context, for example
   "in New Cairo we have from 4.5M to 28M EGP". If the visitor's number is below the floor, it says
   what the nearest option is rather than inventing something cheaper.
3. What matters most: bedrooms, ready versus off-plan, delivery date. Each option offered is one the
   backend can satisfy in that location.
4. It then shows two or three concrete matches from `/api/properties` (title, price, type, area,
   delivery), and asks which one they want to see. If nothing matches, it says so plainly and offers
   the nearest thing that does exist, with the difference named ("closest is a duplex in Cedar Line at
   12.4M, 8% above your range").
5. Contact: name, then phone or email, one field at a time, validated with the same rule set the API
   enforces. It says why it needs each one.
6. Close: it repeats what it understood (location, budget, the unit they chose), says a named advisor
   will call, and creates the enquiry.

## How it decides the project, and who gets it

- Every property and project carries its project. Each project has an owner (a salesperson) in the
  backend, and that mapping is what the assistant reads.
- When the visitor settles on a unit, the enquiry is created against that property, so routing takes
  the project owner. The owner receives the whole conversation: budget, what they liked, which unit,
  that they have no account and want to buy, and the transcript reference.
- If the visitor is undecided between projects, or the project has no owner yet, the enquiry lands in
  the unassigned pool the admin already assigns from, tagged with the locations and units discussed.
- It never hands a visitor to a random salesperson or to the admin.

## What it will not do

- Never quotes a price, a unit or availability the API did not return.
- Never promises a discount, a hold or a delivery date that is not a field in the data.
- Never claims to be a human. It says it is the site assistant and names the advisor who will follow up.
- Never asks for a password, a card or documents. Contact details only.

## Languages

The conversation runs in the language of the page the visitor is on, and switches if they switch.
Arabic is written in the register used on the site (Egyptian, not formal), with the display font for
headings and the Arabic body font for messages. Numbers, prices and dates are formatted per locale
and currency comes from the property record.

## What the backend provides for it

All four of these were open when this flow was written and are now in the API:

1. **Project to owner.** A project carries an owner (`Project.OwnerId`), and routing reads it: the project's owner
   first, then the advisor on the property, then the least loaded salesperson. With
   `Routing:AssignToLeastLoadedWhenUnowned` off, an unowned enquiry stays in the admin's unassigned pool instead.
   The routing reason is stored on the lead, so the advisor knows why it is theirs.
2. **"What exists here, and what does it cost."** `GET /api/match?location=&budget=&beds=&readiness=` answers it
   anonymously from published stock only: the locations that have stock with a count and a price range, up to three
   units within 5% of the budget, and when nothing fits, the nearest alternative with the gap as a percentage. Each
   unit comes back with its project and that project's owner.
3. **The conversation record.** `POST /api/leads` accepts `assistantContext` — budget, currency, location, beds,
   ready versus off-plan, the unit discussed, and the transcript — and stores it with the lead. The admin lead view
   returns it, and the notification the owner receives carries it, so the advisor opens a conversation rather than a
   name. A transcript is at most 200 lines of 2000 characters each.
4. **The enquiry itself.** The same call already took a property and a message; it now takes the structured context
   above and routes on it, which is what turns an assistant hand-off into a lead with a reason attached.

## Open questions for him

- Should the assistant be able to book a viewing slot in the advisor's calendar, or only hand over?
- When two projects match equally, does it ask, or pick the one with the closer budget fit?
- Does the transcript need to be visible to the salesperson in the admin, or only attached to the email?
