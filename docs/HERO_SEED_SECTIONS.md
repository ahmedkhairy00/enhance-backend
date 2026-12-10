# The hero save, and the composed page it carries

Status: built. `PUT /api/admin/content/hero` accepts an optional `seedSections` array and writes it into a page that
has nothing in it yet.

## The defect it closes

A brand new workspace's home page holds **no sections at all**. What a visitor sees is a composed page of four
sections that exists only in the front: the hero, the featured properties, the numbers and the closing call to action.
The first hero save used to create the hero section and nothing else, so the page then held exactly one section and
the front stopped composing: the site collapsed from four sections to a bare hero, and the workspace looked emptier
after saving than before.

## The contract

`PUT /api/admin/content/hero`, body:

```json
{
  "headline": "…", "primaryLabel": "…", "primaryUrl": "/properties",
  "seedSections": [
    { "key": "hero", "kind": "Hero", "title": "…" },
    { "key": "featured", "kind": "FeaturedProperties", "title": "…", "actionLabel": "…", "actionUrl": "/properties" },
    { "key": "numbers", "kind": "Stats", "title": "…", "items": [ { "title": "Properties", "value": "48" } ] },
    { "key": "close", "kind": "Cta", "title": "…", "actionLabel": "Talk to us", "actionUrl": "/#contact" }
  ]
}
```

- The front sends the sections it is **currently rendering**. The shape is the public page's own section shape
  (`GET /api/content/pages/{slug}`), so the front posts back what it already has: an `id`, or any field this
  contract does not name, is ignored.
- The API writes them **only when the page the hero lands on currently has zero sections**, and it reads that count
  from the database immediately before the write, in the same request. If the page has one section or more, the array
  is ignored completely and the save behaves exactly as it did before.
- The hero itself is always written by the hero fields, never by the array: a `hero` entry in `seedSections` is
  skipped, so the page cannot end up with two.
- Order: the hero is first, the seeded sections follow in the order they were sent.

## Idempotent, and why nothing comes back

A second save finds a page that already has sections (the hero from the first save), so it writes nothing: nothing is
duplicated, and nothing a tenant removed is recreated. There is no separate marker or flag doing that work. The admin
API has no route that creates or deletes a section, so once the hero exists the page can never become empty again and
the seeding branch cannot fire a second time.

## What the backend does not do

- It does not know what a composed page contains. The list stays the front's; the backend persists what it is given
  and nothing more.
- It does not translate seeded sections. They are written in the language the front sent them in; the ordinary
  translation endpoints and the missing-translation report cover them like any other section.
- It does not validate section semantics beyond shape: every entry needs a `key` and a `kind` from
  `SectionKind`, at most 20 sections and 40 items each. A bad entry refuses the whole request with a 400 before
  anything is written, so a page is never half composed.

## Response

`{ "saved": true, "sectionId": "…", "slides": 1, "seeded": 3 }`. `seeded` is how many sections the request actually
wrote: 0 when the page already had sections, or when the array was absent or empty.

## Tests

`tests/Enhance.Api.Tests/HeroSeedSectionsTests.cs` holds the four cases that matter: an empty page takes the sections
and the public site renders every one of them; a second save adds nothing; a page with its own sections is untouched
even when a different array is present; an empty or absent array behaves as before. A fifth test proves a bad section
refuses the request and leaves the page empty.
