#!/usr/bin/env bash
# Read-only Durable Object usage for posekit-relay, from Cloudflare's GraphQL analytics, using wrangler's login.
#
#   scripts/usage.sh [DAY] [DAYS]
#
# DAY (YYYY-MM-DD, default yesterday UTC) picks the day for the top-hubs table; DAYS (default 14) is how far back the
# daily totals go. Duration is billed at 128 MB per awake object, so GB-s = awake seconds x 0.128. The Workers Paid
# plan includes 400,000 GB-s and 1M requests per billing period. Needs curl and jq.
set -euo pipefail

DAY="${1:-$(date -u -d yesterday +%F 2>/dev/null || date -u -v-1d +%F)}"
DAYS="${2:-14}"
FROM="$(date -u -d "$DAY -$((DAYS - 1)) days" +%F 2>/dev/null || date -u -j -v-"$((DAYS - 1))"d -f %F "$DAY" +%F)"
SCRIPT="posekit-relay"

# `whoami` refreshes an expired OAuth token as a side effect.
npx --yes wrangler whoami >/dev/null 2>&1 || { echo "wrangler isn't logged in: run npx wrangler login" >&2; exit 1; }
CONFIG="${WRANGLER_CONFIG_FILE:-}"
for candidate in "$HOME/.config/.wrangler/config/default.toml" "$HOME/Library/Preferences/.wrangler/config/default.toml" \
                 "$HOME/.wrangler/config/default.toml"; do
  [[ -z "$CONFIG" && -f "$candidate" ]] && CONFIG="$candidate"
done
TOKEN="$(sed -n 's/^oauth_token = "\(.*\)"$/\1/p' "${CONFIG:?no wrangler config found; set WRANGLER_CONFIG_FILE}")"
api() { curl -sf "https://api.cloudflare.com/client/v4/$1" -H "Authorization: Bearer $TOKEN" "${@:2}"; }

ACCOUNT="$(api accounts | jq -r '.result[0].id')"
NAMESPACES="$(api "accounts/$ACCOUNT/workers/durable_objects/namespaces?per_page=100" \
  | jq -c --arg s "$SCRIPT" '[.result[] | select(.script == $s) | {id, class}]')"
IDS="$(jq -c '[.[].id]' <<<"$NAMESPACES")"
HUB="$(jq -r '.[] | select(.class == "DeviceHub") | .id' <<<"$NAMESPACES")"

QUERY="$(jq -n --arg a "$ACCOUNT" --arg from "$FROM" --arg day "$DAY" --argjson ids "$IDS" --arg hub "$HUB" '{
  query: "query($a: String!, $from: Date!, $day: Date!, $ids: [String!], $hub: String!) { viewer { accounts(filter: {accountTag: $a}) {
    daily: durableObjectsPeriodicGroups(limit: 1000, filter: {date_geq: $from, date_leq: $day, namespaceId_in: $ids}, orderBy: [date_ASC]) {
      dimensions { date namespaceId } sum { duration } }
    top: durableObjectsPeriodicGroups(limit: 10, filter: {date: $day, namespaceId: $hub}, orderBy: [sum_activeTime_DESC]) {
      dimensions { objectId name } sum { activeTime } }
    connects: durableObjectsInvocationsAdaptiveGroups(limit: 10000, filter: {date: $day, namespaceId: $hub, type: \"http\"}) {
      dimensions { objectId } sum { requests } }
    requests: durableObjectsInvocationsAdaptiveGroups(limit: 1000, filter: {date_geq: $from, date_leq: $day, namespaceId_in: $ids}) {
      dimensions { date } sum { requests } } } } }",
  variables: {a: $a, from: $from, day: $day, ids: $ids, hub: $hub}}')"

RESULT="$(api graphql -H 'Content-Type: application/json' --data-binary "$QUERY")"
if [[ "$(jq '.errors | length' <<<"$RESULT")" != "0" ]]; then jq '.errors' <<<"$RESULT" >&2; exit 1; fi

table() { jq -r --argjson ns "$NAMESPACES" ".data.viewer.accounts[0] as \$r | $1" <<<"$RESULT" | column -t -s $'\t'; }

echo "GB-s per day, $FROM .. $DAY (requests: invocations, before the 20:1 WebSocket discount)"
table '($ns | map({key: .id, value: .class}) | from_entries) as $class
  | ($r.requests | group_by(.dimensions.date) | map({key: .[0].dimensions.date, value: (map(.sum.requests) | add)}) | from_entries) as $req
  | (["date", "DeviceHub", "CharacterInbox", "Budget", "total", "requests"] | @tsv),
    ($r.daily | group_by(.dimensions.date)[]
      | (map({key: $class[.dimensions.namespaceId], value: .sum.duration}) | from_entries) as $d
      | [.[0].dimensions.date, ($d.DeviceHub // 0 | floor), ($d.CharacterInbox // 0 | floor), ($d.Budget // 0 | floor),
         (map(.sum.duration) | add | floor), ($req[.[0].dimensions.date] // 0)] | @tsv)'

echo
echo "Top hubs by awake time on $DAY (a healthy hub is awake well under 1 s per connection)"
table '($r.connects | map({key: .dimensions.objectId, value: .sum.requests}) | from_entries) as $c
  | (["device", "awake_s", "connections", "awake_s/connection"] | @tsv),
    ($r.top[] | ($c[.dimensions.objectId] // 0) as $n
      | [(.dimensions.name // .dimensions.objectId)[0:8], (.sum.activeTime / 1e6 | floor), $n,
         (if $n > 0 then (.sum.activeTime / 1e6 / $n * 10 | floor / 10) else "-" end)] | @tsv)'

echo
table '"Connections on the day: \($r.connects | map(.sum.requests) | add // 0) from \($r.connects | length) devices"'
