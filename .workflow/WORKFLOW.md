# Claude Code Workflow: Worktree + DB Clone + Design System

One task = one git worktree + one database clone + one port.
Six stages: **Init -> Plan -> Review -> Work log -> Test -> Handoff**.
Two tracks: **Backend track** and **UI track** (design system first, then screens).

---

## 0. Golden rules (apply to every stage)

1. **Assume nothing.** Every fact about the project (language, framework, database, test command, package manager, design tool, fonts, colors) must come from evidence: a file in the repo, a command output, a Figma node, or an answer from me. If there is no evidence, write `UNKNOWN` and ask me. Never guess.
2. **Evidence format.** Every fact is written as `fact: value (source: path/to/file:line or Figma node id or "user said")`.
3. **Files are memory.** The chat can be compacted at any time. Anything that matters lives in `tasks/<id>/*.md`.
4. **Main agent = orchestrator.** It talks to me, writes code, validates. Sub agents research, design, review, stress test, and write **reports in .md**. They do not write production code.
5. **Never hardcode design values.** No raw hex colors, pixel spacing, font sizes, or radii in components. Everything comes from tokens.
6. **Stop points.** After Review I must approve. After Handoff I must confirm cleanup.
7. **Destructive actions** (dropping a DB, removing a worktree, deleting files) need my explicit confirmation, every time.

---

## 1. Folder layout

```
CLAUDE.md                         # short pointer to this file + project facts summary
.workflow/
  PROJECT_FACTS.md                # discovered facts with evidence (created once, Stage 0)
  DESIGN_SYSTEM.md                # design foundations (UI track, created once)
  design-tokens.<ext>             # real tokens file in the project's own format
  COMPONENT_INVENTORY.md          # atoms / molecules / organisms with status
.claude/commands/
  discover.md  init.md  plan.md  review.md  work.md  test.md  handoff.md
  design-intake.md  design-system.md  ui-verify.md
scripts/task-init.sh              # built from PROJECT_FACTS.md, never hardcoded
scripts/task-cleanup.sh
tasks/<id>/  TASK.md PLAN.md REPORT_*.md WORK_LOG.md E2E_TEST_REPORT.md BUGS.md FRONTEND_API_CHANGES.md UI_NOTES.md
```

## 2. Stage 0: Discover (once per project, re-run if the stack changes)

Inspect the repository and write `.workflow/PROJECT_FACTS.md`. Do not guess. Every line needs a source (file path or command output). If something cannot be found, write `UNKNOWN`.

Record: languages and frameworks with versions; package manager and lockfile; exact install, dev, build, lint and test commands; database engine and version, how the app connects, where migrations live and how they run; whether a sandbox/template database exists and its name; env files and which variables hold DB URL, port and secrets (names only, never values); API style, router location, API docs tooling; frontend stacks that consume the API; design tool and link; git default branch and branch naming convention.

Finish with a list of UNKNOWN items and ask about each one. Do not continue until answered.

Database clone reference: PostgreSQL `createdb -T <template> <new>`; MySQL/MariaDB `mysqldump` piped into `mysql` after `CREATE DATABASE`; SQLite copy the file; MongoDB `mongodump` and `mongorestore`; anything else ask.

## 3. Stage 1: Init (per task)

Code: `git worktree add ../wt-<id> -b <branch>`. Database: clone of the sandbox DB named `e2e_task_<id>`. Port: derived from the task id, checked free before use. Env: copy of the env file with only the DB name and port changed.

Steps: read PROJECT_FACTS.md and ask about anything UNKNOWN; generate or update `scripts/task-init.sh` using only recorded commands and show it before first run; run it and report worktree path, DB name, port, env path; verify the worktree builds, the app starts on its port and connects to the cloned DB, with evidence; create `tasks/<id>/TASK.md` with goal, requirements, acceptance criteria, links, out of scope and open questions; run design-intake when the task has UI; ask about every open question before moving on.

Parallel tasks: one session per worktree. Tasks never share a DB, a port or a branch.

## 4. Stage 2: Plan

Read TASK.md and PROJECT_FACTS.md, write `PLAN.md` as numbered steps; each step lists files to touch, why, and how we know it is done. Sections: data changes (migration), API (method, path, request, response), validation and error codes, UI work, tests and local E2E.

Use sub agents: a design agent proposes the approach, a research agent reads existing code and reports conventions and reusable parts, a stress-test agent's only job is to break the plan and return a numbered list of gaps. Merge results, fix every gap in PLAN.md or record it under Accepted risks with a reason. Do not write implementation code at this stage.

## 5. Stage 3: Review

Two sub agents take different positions, review each other, and converge. The main agent validates. Each writes `REPORT_<name>.md` in the form "I choose X because Y" with trade-offs and evidence. They read and challenge each other's report until they agree, or until the disagreement is clearly stated. The main agent then validates the agreed solution against TASK.md acceptance criteria and PROJECT_FACTS.md, updates PLAN.md, lists anything still disputed, and stops for approval. No code.

## 6. Stage 4: Work log (the step that matters most)

Before anything: if WORK_LOG.md exists, read it and continue from "Next". Implement PLAN.md one step at a time. After every step append an entry: step number and title with timestamp, what changed, files, decisions and why, commands run with pass/fail, open issues, and the exact next action.

Run the project's lint and test commands after each step. If something in the plan turns out to be wrong, stop, write it in WORK_LOG.md and ask. Never skip a step or mark it done without evidence. Commit after each green step with a clear message.

## 7. Stage 5: Test

Act as a QA engineer. Do not trust the code, verify behavior. Run a local E2E against the task's own cloned DB, never the sandbox.

Start the server in the worktree on its own port and confirm it uses the cloned DB. Call every endpoint over HTTP the way Swagger would. Cover happy path, every documented error code, validation edges, empty and huge input, duplicates, deleted and soft-deleted rows, permissions, dates and time zones, repeated calls, and paths nobody handled.

Write `E2E_TEST_REPORT.md` with request, response, expected vs actual, pass/fail per call. Write each failure to `BUGS.md` with id, title, repro, expected, actual, severity and status. Fix each bug, log the fix, then RE-TEST FROM THE START. Repeat until BUGS.md has zero open items. Run ui-verify when the task has UI.

## 8. UI track: design system first, then screens

Never build a screen before the foundations exist.

Design sources in this order: a connected Figma tool reading the file directly with node ids as evidence; exports, screenshots, PDF or a tokens JSON; paper or hand sketches, where the agent first describes exactly what it sees and asks for confirmation, and anything not drawn is UNKNOWN; with no design at all, ask for a direction and never invent a brand.

**design-intake**: write `UI_NOTES.md` with the sources list, for each screen or block its name, purpose, regions, what is visible and what is not, the interactive states shown and those missing, the responsive behavior shown and what is missing, and an UNKNOWN list. Ask about every UNKNOWN.

**design-system**, once per project: produce `DESIGN_SYSTEM.md`, the tokens file in the format the project actually uses, and `COMPONENT_INVENTORY.md`. Extract values from the design with each token's source recorded; mark missing values UNKNOWN and ask; merge near-duplicates only after approval; name tokens by role, keeping a raw palette layer and a semantic layer on top.

DESIGN_SYSTEM.md must cover: sources; colour (raw palette scales plus semantic text, background, border, action and feedback roles, dark mode, and a contrast ratio for each text/background pair targeting at least 4.5:1); typography (families and where they load from, a scale with size, line height, weight and letter spacing, and RTL/Arabic support); spacing (base unit and scale, container widths, grid columns, gutters, page margins per breakpoint); breakpoints; shape and depth (radius scale, border widths, shadows, opacity, z-index layers); motion (durations, easing, reduced motion); iconography and imagery; states (hover, focus with visible ring, pressed, disabled, loading, error, empty, selected); accessibility rules (focus order, minimum touch target, labels, contrast, motion preferences).

Atomic structure, built in order, never starting a level before the one under it is done and reviewed: tokens; atoms (button, input, checkbox, radio, switch, label, icon, badge, avatar, divider, spinner, tag) using tokens only with all states and no business logic; molecules (form field, search bar, card header, list item, dropdown, toast) built only from atoms; organisms (navbar, sidebar, data table, form, modal, card grid, footer); templates with named regions and no real data; pages and screens with real data and routes.

The inventory records component, level, whether it is in the design, variants, states covered, whether it is built and where it is used, plus props/API, tokens used, a11y notes and the design frame it matches. Reuse rather than create when a block can be built from existing components.

PLAN.md's UI section lists tokens to add or change, components to add by level, and screens to build, in that order. WORK_LOG.md records the component, the design node it matches and the tokens used. A review sub agent audits duplicated components, hardcoded values, missing states and naming drift.

**ui-verify**: search the diff for hardcoded colours, font sizes, spacing and radii outside the tokens file, each one a bug; render every screen at each design breakpoint and compare side by side; check every state; check accessibility; check that every component is in the inventory with no duplicates; write mismatches to BUGS.md with a `UI-` prefix, fix and re-verify from the start. If visual comparison is impossible, say so and list what must be checked by hand.

## 9. Stage 6: Handoff

Write `FRONTEND_API_CHANGES.md` for the web and mobile teams from the real E2E run: summary of what changed and why; every new or changed endpoint with method, path, auth and status codes; request and response JSON copied from the E2E report; validation rules and error codes with example bodies; breaking changes and migration notes; fields the UI needs per screen matched to the same design screens with node ids; new or changed tokens and components; known limitations and open questions. Then show the cleanup commands and wait for confirmation before running them.

## 10. Quick run order

`discover` once per project; `design-system` once per project with UI; then per task: `init`, `plan`, `review` (he approves), `work`, `test` (includes ui-verify), `handoff` (he confirms cleanup). Run `init` for several tasks, one session each, and they proceed in parallel without touching each other.

## 11. Suggested CLAUDE.md

Follow `.workflow/` and `tasks/<id>/` files. They are the source of truth after any context reset. Read PROJECT_FACTS.md before assuming anything; if a fact is UNKNOWN, ask. Never hardcode design values; use `.workflow/design-tokens`. Sub agents write reports, the main agent writes code. Ask before any destructive action.

## 12. Definition of done (per task)

All acceptance criteria met with evidence; PLAN.md approved and WORK_LOG.md complete; lint and tests green; E2E report written and BUGS.md with zero open items; UI matches the design with no hardcoded values and all states covered; FRONTEND_API_CHANGES.md written from real responses; cleanup confirmed by him.

## Browser-level form check (added 2026-12-08)

The HTTP-level stage is not enough on its own: it passed while every reactive form in the app was
unbound (nx-field was not a ControlValueAccessor, so no keystroke reached the model).

Before calling any form work done, run the real forms in a real browser:

    node scripts/e2e-forms.mjs          # in enhance-web, with the app and API running

It fills the public enquiry form with bad input and asserts three field errors appear, fills it
correctly and asserts the confirmation, then tries the staff login with a wrong password and asserts
it is rejected before signing in properly. It also captures the request sent to `/api/leads` and fails
if the typed name or email is missing from the payload, so a value that disappears on the way out is
caught and not only a form that looks right on screen. It exits non-zero on any failure.

Two more browser checks run the same way, against the same running app:

    node scripts/check-keyboard.mjs     # Tab through every screen: no invisible focus, no trap
    node scripts/check-errors.mjs       # submit each form empty: announced error, focus on first invalid field
    node scripts/check-assistant.mjs    # the assistant through to a stored lead, with its conversation

`check-errors.mjs` asserts what a screen-reader user depends on: the first invalid field takes focus, it
carries `aria-invalid="true"`, and its `aria-describedby` points at text with `role="alert"`. Run it after
any change to a form, a field component or the focus handling.

## Additive schema changes while `dotnet ef` is unavailable (added 2026-12-08)

The EF tooling does not run in the build environment, so additive columns are applied at startup by
`Data/SchemaPatches.cs`: each statement is guarded by an existence check against the provider's own catalog
(`pragma_table_info` on SQLite, `sys.columns` on SQL Server), so starting the app twice changes nothing. It runs
after `EnsureCreated`/`Migrate` and before seeding, and logs every column it adds.

Rules for this path:
- Add the column to the entity, then add one line to the `Columns` list in `SchemaPatches`.
- Never put a destructive statement there. Drops, renames and type changes wait for a real migration.
- When `dotnet ef` is available, generate the migration and check that it describes exactly the columns in that
  list, then remove them from the list in the same commit so the two cannot diverge.

`check-assistant.mjs` answers the four questions, takes the nearest option, fills the enquiry form and submits
it, then asserts the request carried the chosen project and the conversation rows. It types with real key
events: setting `.value` and dispatching a synthetic `input` event races the re-render and can leave a form that
looks filled but is empty in the model.
