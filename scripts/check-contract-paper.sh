#!/usr/bin/env bash
# Reads the paper, not the assertion.
#
# A contract PDF is laid out in a direction, and a passing unit test cannot see which way a line came out: the string it
# asserts is correct in both directions. This renders the three things that have printed wrong on a real page - a
# numbered clause, a party line carrying a Latin name, and the frozen date in the footer - in both languages, and checks
# where the tokens actually sit. Run it on demand, and on any change that touches Infrastructure/Pdf.
#
#   scripts/check-contract-paper.sh          # builds this worktree, renders, checks
#   KEEP=1 scripts/check-contract-paper.sh   # leaves the PDFs, PNGs and html behind to look at
#   PORT=5200 ...                            # first port to try; it walks forward if one is busy
#
# Needs: dotnet, curl, jq, python3 and poppler's pdftotext. Exits non-zero when a token is in the wrong place.
set -euo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
PORT="${PORT:-5199}"
WORK="${WORK:-$(mktemp -d)}"
DB="${WORK}/paper.db"
OUT="${WORK}/paper"
mkdir -p "${OUT}" "${WORK}/media" "${WORK}/outbox"

for tool in dotnet curl jq python3 pdftotext; do
  command -v "${tool}" >/dev/null || { echo "missing ${tool}" >&2; exit 2; }
done

cleanup() {
  if [ -n "${SERVER_PID:-}" ]; then kill "${SERVER_PID}" 2>/dev/null || true; fi
  if [ -z "${KEEP:-}" ]; then rm -rf "${WORK}"; else echo "kept: ${OUT}"; fi
}
trap cleanup EXIT

# A port already answering is somebody else's run, not ours: walk forward rather than binding into an error that reads
# like the script is broken.
for candidate in $(seq "${PORT}" $((PORT + 9))); do
  if ! curl -s -o /dev/null -m 1 "http://127.0.0.1:${candidate}/api/health"; then PORT="${candidate}"; break; fi
done

echo "building"
dotnet build "${REPO_ROOT}/Enhance.Api.csproj" -v q >/dev/null

echo "starting the api on ${PORT}"
(
  cd "${REPO_ROOT}"
  Database__Provider=Sqlite ConnectionStrings__Sqlite="Data Source=${DB}" \
  ASPNETCORE_ENVIRONMENT=Development Seed__AdminPassword='Paper!Check123' \
  ASPNETCORE_URLS="http://127.0.0.1:${PORT}" Tenancy__DefaultSlug=enhance \
  Storage__LocalRoot="${WORK}/media" Email__Provider=File Email__OutboxPath="${WORK}/outbox" \
  dotnet bin/Debug/net10.0/Enhance.Api.dll >"${WORK}/api.log" 2>&1
) &
SERVER_PID=$!

HOST="Host: enhance.127.0.0.1.nip.io:${PORT}"
BASE="http://127.0.0.1:${PORT}"
TOKEN=""
for _ in $(seq 1 45); do
  sleep 1
  TOKEN="$(curl -s -m 5 -H "${HOST}" -H 'Content-Type: application/json' \
    -d '{"email":"admin@enhance.local","password":"Paper!Check123"}' \
    "${BASE}/api/auth/login" 2>/dev/null | jq -r '.token // empty' 2>/dev/null || true)"
  [ -n "${TOKEN}" ] && break
done
[ -n "${TOKEN}" ] || {
  echo "the api never accepted a login" >&2
  tail -5 "${WORK}/api.log" >&2
  echo "full log: ${WORK}/api.log" >&2
  exit 2
}

# The shapes that have printed wrong: a numbered clause, and a party line whose value is a Latin name. Written as a
# template so the paper itself is what gets checked.
AR_BODY='اتفاق بيع بتاريخ {{issueDate}} بين {{sellerName}} (البائع) و{{buyerName}} (المشتري) ويمثله {{sellerRepresentative}}.

1. يلتزم المشتري بسداد {{depositAmount}} عند التوقيع.
2. يلتزم المشتري بسداد {{installmentCount}} قسطًا بقيمة {{installmentAmount}}.'
EN_BODY='This sale agreement is made on {{issueDate}} between {{sellerName}} (the seller) and {{buyerName}} (the buyer), represented by {{sellerRepresentative}}.

1. The buyer pays {{depositAmount}} on signature.
2. The buyer pays {{installmentCount}} instalments of {{installmentAmount}}.'

AR_BODY="${AR_BODY}" EN_BODY="${EN_BODY}" python3 - <<'PY'
import json, os
for language, variable in (("ar", "AR_BODY"), ("en", "EN_BODY")):
    body = os.environ[variable]
    open(f"/tmp/paper-template-{language}.json", "w", encoding="utf-8").write(
        json.dumps({"type": "sale", "languageCode": language, "body": body}, ensure_ascii=False))
PY

for language in ar en; do
  code="$(curl -s -m 15 -X PUT -H "${HOST}" -H "Authorization: Bearer ${TOKEN}" -H 'Content-Type: application/json' \
    --data-binary "@/tmp/paper-template-${language}.json" "${BASE}/api/admin/contracts/template" -o /dev/null -w '%{http_code}' || true)"
  [ "${code}" = "200" ] || { echo "could not write the ${language} template (${code})" >&2; exit 2; }
done

# Seeding keeps writing after the first login is accepted, so a unit can be a second or two behind the door.
PROPERTY=""
for _ in $(seq 1 30); do
  PROPERTY="$(curl -s -m 10 -H "${HOST}" -H "Authorization: Bearer ${TOKEN}" \
    "${BASE}/api/admin/properties?pageSize=1" | jq -r '.items[0].id // empty' || true)"
  [ -n "${PROPERTY}" ] && break
  sleep 1
done
[ -n "${PROPERTY}" ] || { echo "the seeded workspace has no unit to write a contract on" >&2; exit 2; }

CONTRACT="$(curl -s -m 15 -X POST -H "${HOST}" -H "Authorization: Bearer ${TOKEN}" -H 'Content-Type: application/json' \
  -d "{\"propertyId\":\"${PROPERTY}\",\"type\":\"sale\",\"status\":\"issued\",\"sellerName\":\"Marina Crest Realty\",\"sellerRepresentative\":\"Ahmed Khairy\",\"buyerName\":\"Nour Hassan\",\"totalAmount\":4200000,\"currency\":\"EGP\",\"depositAmount\":420000,\"installmentCount\":12,\"installmentAmount\":315000,\"issueDate\":\"2026-12-12\"}" \
  "${BASE}/api/admin/contracts" | jq -r '.id // empty' || true)"
[ -n "${CONTRACT}" ] || { echo "the contract was not created" >&2; exit 2; }

for language in ar en; do
  curl -s -m 25 -H "${HOST}" -H "Authorization: Bearer ${TOKEN}" \
    "${BASE}/api/admin/contracts/${CONTRACT}/pdf?lang=${language}" -o "${OUT}/contract-${language}.pdf" \
    -w "${language} pdf: %{http_code} %{size_download} bytes\n"
done

python3 - "${OUT}" <<'PY'
import pathlib, re, subprocess, sys

out = pathlib.Path(sys.argv[1])
failures = []
MONTHS = {"ar": "برمسيد", "en": "December"}   # the glyph order the page stores the month name in

def rows_of(pdf):
    """Every word on page one with the box it occupies. Where a token sits is what a reader sees."""
    html = out / (pdf.stem + ".html")
    subprocess.run(["pdftotext", "-bbox", "-f", "1", "-l", "1", str(pdf), str(html)], check=True)
    rows = {}
    for xmin, ymin, xmax, ymax, text in re.findall(
            r'<word xMin="([\d.]+)" yMin="([\d.]+)" xMax="([\d.]+)" yMax="([\d.]+)">([^<]*)</word>',
            html.read_text(encoding="utf-8")):
        rows.setdefault(round(float(ymin), 0), []).append((float(xmin), text))
    return {y: sorted(v) for y, v in rows.items()}

def check(condition, message):
    if not condition:
        failures.append(message)

for language in ("ar", "en"):
    pdf = out / f"contract-{language}.pdf"
    if not pdf.exists() or pdf.stat().st_size < 1000:
        failures.append(f"{language}: no pdf was rendered")
        continue
    rows = rows_of(pdf)
    rtl = language == "ar"
    # A number in an Arabic line comes out of the page as "1." when the stop sits to its right and as ".1" when it
    # sits to its left: the page stores glyphs in the order they are drawn, so which side the stop landed on says
    # nothing about the defect. Both are the marker; a bare number is not, so the stop is still required.
    marker = re.compile(r"\d{1,3}[.)]|[.)]\d{1,3}")

    # A numbered clause: the number starts the clause, so on an Arabic page it is the rightmost token of its line and on
    # an English page the leftmost. The other way round prints the sentence first and the number at the far end.
    clauses = [(y, row) for y, row in rows.items() if any(marker.fullmatch(t) for _, t in row)]
    check(len(clauses) >= 2, f"{language}: the paper carries no numbered clause to check")
    for y, row in clauses:
        numbers = [(x, t) for x, t in row if marker.fullmatch(t)]
        if not numbers:
            continue
        x, token = numbers[0]
        edge = row[-1][0] if rtl else row[0][0]
        check(abs(x - edge) < 0.5,
              f"{language}: the clause at y={y} puts '{token}' at x={x:.0f}, not at the {'right' if rtl else 'left'} "
              f"end of its line ({'rightmost' if rtl else 'leftmost'} token at x={edge:.0f}) - the number does not "
              f"start the clause for a reader")

    # The party line: a Latin name inside a sentence stays on the line that introduces it instead of being pushed to a
    # line of its own at the far end.
    # The party line: the words that introduce the representative must be followed by the name, not left dangling.
    # The assertion is deliberately the weaker, honest one. The defect was the label stranded away from its value -
    # the name pushed onto a line of its own at the far end, or the label left after the address - so what is checked
    # is that the label is immediately followed, in reading order, by a word of the name. Requiring the whole name on
    # one line would fail a correct page on an ordinary word wrap, and it would still pass the old page, where the
    # name and the label sat on one line in the wrong order. Do not tighten it back.
    # The words the paper prints before the name, as the page stores them: the Arabic label in the glyph order the
    # month name below is stored in, and the English phrase itself rather than the bare preposition, so it cannot be
    # matched inside some other word.
    introducer = ["هلثميو"] if rtl else ["represented", "by"]
    found_label = False
    for row in rows.values():
        order = sorted(row, key=lambda token: -token[0]) if rtl else sorted(row, key=lambda token: token[0])
        texts = [t for _, t in order]
        for position in range(len(texts)):
            window = texts[position:position + len(introducer)]
            if len(window) < len(introducer) or not all(word in window[i] for i, word in enumerate(introducer)):
                continue
            found_label = True
            following = texts[position + len(introducer)] if position + len(introducer) < len(texts) else ""
            check("Ahmed" in following or "Khairy" in following,
                  f"{language}: the words that introduce the representative are followed by '{following}', not by his "
                  f"name - the label is detached from its value")
    # A loop that never finds the label asserts nothing, so a page that lost the introduction altogether would pass.
    # The label has to be on the paper for the assertion above to mean anything.
    check(found_label,
          f"{language}: the words that introduce the representative are not on the page at all "
          f"({[t for row in rows.values() for _, t in row][:40]})")

    # The frozen date: day, month, year in the order the language reads a date, and no clock on a signed paper.
    footer = rows[max(rows)]
    month = [(x, t) for x, t in footer if t == MONTHS[language]]
    check(len(month) == 1, f"{language}: the footer carries no month name ({[t for _, t in footer]})")
    if len(month) == 1:
        month_x = month[0][0]
        day = [(x, t) for x, t in footer if re.fullmatch(r"\d{1,2}", t) and (x > month_x if rtl else x < month_x)]
        year = [(x, t) for x, t in footer if re.fullmatch(r"\d{4}", t)]
        check(len(year) == 1, f"{language}: the footer does not carry one year ({[t for _, t in footer]})")
        check(bool(day), f"{language}: no day sits {'after' if rtl else 'before'} the month name in the footer "
                         f"({[t for _, t in footer]}) - the date does not start where this language starts it")
        if day and len(year) == 1:
            day_x = max(day)[0] if rtl else min(day)[0]
            year_x = year[0][0]
            check((day_x > month_x > year_x) if rtl else (day_x < month_x < year_x),
                  f"{language}: the footer date does not read day, month, year for this language "
                  f"(day at x={day_x:.0f}, month at x={month_x:.0f}, year at x={year_x:.0f})")
    check(not any(re.fullmatch(r"\d{1,2}:\d{2}", t) for _, t in footer),
          f"{language}: the footer carries a clock ({[t for _, t in footer if ':' in t]}) - a frozen copy is a date")

if failures:
    print("contract paper: FAILED")
    for failure in failures:
        print(f"  - {failure}")
    sys.exit(1)
print("contract paper: ok - the numbered clauses, the party line and the frozen date read in the right order, no clock")
PY
