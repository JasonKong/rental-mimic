#!/usr/bin/env bash
# Times allocation on a running API at Auckland (AKL01), for the product with the most free units
# from tomorrow 08:00 to the day after next 17:00: a hold of one unit, and the confirmation of a
# quote for one. Each hold is released and each order cancelled straight after, untimed, so the
# bookings allocation reads stay as they were. Like scripts/measure.sh it is meant for the
# database that `dotnet run -- seed-large` builds; the design's M8 section has the numbers.
#
#   MEASURE_PASSWORD=<the seeded users' password> scripts/measure-allocation.sh [base-url] [runs]
#
# Each step runs <runs> times (default 20) to warm up, then <runs> times again, timed. The script
# prints the median and the slowest time in milliseconds, as curl measures them from this machine.
set -euo pipefail

base="${1:-http://localhost:5180}"
runs="${2:-20}"
jar="$(mktemp)"
body="$(mktemp)"
trap 'rm -f "$jar" "$body"' EXIT

jq --null-input --arg password "${MEASURE_PASSWORD:?Set MEASURE_PASSWORD to the seeded users\' password.}" \
  '{email: "admin@example.test", password: $password}' \
  | curl --silent --fail --cookie-jar "$jar" --header 'Content-Type: application/json' --data @- \
    --output /dev/null "$base/api/auth/login"

get() { curl --silent --fail --cookie "$jar" "$base$1"; }
# POST or DELETE with a JSON body; prints the response body, or the problem and fails.
send() {
  local method="$1" path="$2" data="$3"
  shift 3
  curl --silent --fail-with-body --cookie "$jar" --request "$method" --header 'Content-Type: application/json' \
    "$@" --data "$data" "$base$path"
}
day() { TZ=Pacific/Auckland jq --null-input --raw-output "now + 86400 * $1 | localtime | strftime(\"%Y-%m-%d\")"; }

from="$(day 1)T08:00"
to="$(day 3)T17:00"
branch="$(get '/api/branches?pageSize=100' | jq '.items[] | select(.code == "AKL01") | .id')"
product="$(get "/api/availability/search?branchId=$branch&from=$from&to=$to&pageSize=100" | jq '.items | max_by(.free) | .productId')"
customer="$(get '/api/customers?pageSize=1' | jq '.items[0].id')"
hold="$(jq --null-input --compact-output --argjson branch "$branch" --argjson product "$product" --arg from "$from" --arg to "$to" \
  '{branchId: $branch, productId: $product, quantity: 1, startAt: $from, endAt: $to}')"
quote="$(jq --null-input --compact-output --argjson branch "$branch" --argjson product "$product" --argjson customer "$customer" \
  --arg from "$from" --arg to "$to" \
  '{branchId: $branch, customerId: $customer, pickupAt: $from, returnAt: $to, lines: [{productId: $product, quantity: 1}]}')"

# A hold of one unit, timed, then released.
hold_once() {
  local took
  took="$(curl --silent --fail-with-body --cookie "$jar" --header 'Content-Type: application/json' --data "$hold" \
    --output "$body" --write-out '%{time_total}' "$base/api/availability/holds")"
  send DELETE "/api/availability/holds/$(jq --raw-output '.groupId' "$body")" '' > /dev/null
  echo "$took"
}

# A quote for one unit, untimed; its confirmation, timed; then it is cancelled.
confirm_once() {
  local order id took
  order="$(send POST /api/orders "$quote")"
  id="$(jq '.id' <<< "$order")"
  took="$(curl --silent --fail-with-body --cookie "$jar" --header 'Content-Type: application/json' \
    --header "If-Match: \"$(jq --raw-output '.version' <<< "$order")\"" --data '{}' \
    --output "$body" --write-out '%{time_total}' "$base/api/orders/$id/confirm")"
  send POST "/api/orders/$id/cancel" '{}' --header "If-Match: \"$(jq --raw-output '.version' "$body")\"" > /dev/null
  echo "$took"
}

report() {
  sort -n | awk -v name="$1" '
    { t[NR] = $1 * 1000 }
    END { printf "%-34s median %6.1f ms   slowest %6.1f ms\n", name, t[int((NR + 1) / 2)], t[NR] }'
}

echo "Branch $branch (AKL01), product $product, customer $customer, $from to $to, $runs runs each after as many to warm up"
for _ in $(seq 1 "$runs"); do hold_once > /dev/null; confirm_once > /dev/null; done
for _ in $(seq 1 "$runs"); do hold_once; done | report 'Hold one unit'
for _ in $(seq 1 "$runs"); do confirm_once; done | report 'Confirm a quote for one unit'
