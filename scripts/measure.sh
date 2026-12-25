#!/usr/bin/env bash
# Times the main read endpoints of a running API at Auckland (AKL01): the availability search,
# count, calendar and timeline for its largest product, the order list and its text search, the
# asset search, an order, the branch board, (M19) the units due for service, (M17) the three reports over a quarter and (M18) the public
# reads of the catalogue: rates, product bands and alternatives for a page of 24 products, a search, and
# (M22) the search that lists only what is free. It is meant for the database that
# `dotnet run -- seed-large` builds; the design's M6 section has the numbers and how to start the
# API on that database.
#
#   MEASURE_PASSWORD=<the seeded users' password> scripts/measure.sh [base-url] [runs]
#
# Every request is sent <runs> times (default 20) to warm up, then <runs> times again, timed. The
# script prints the median and the slowest time in milliseconds, as curl measures them from this
# machine. Without the warm-up the first run is slower: on an API just started, .NET is still
# optimising the code it runs (the availability calendar took 2.7 times as long), and on a database
# just built, SQL Server creates statistics during the first queries and compiles some plans again.
set -euo pipefail

base="${1:-http://localhost:5180}"
runs="${2:-20}"
jar="$(mktemp)"
trap 'rm -f "$jar"' EXIT

jq --null-input --arg password "${MEASURE_PASSWORD:?Set MEASURE_PASSWORD to the seeded users\' password.}" \
  '{email: "admin@example.test", password: $password}' \
  | curl --silent --fail --cookie-jar "$jar" --header 'Content-Type: application/json' --data @- \
    --output /dev/null "$base/api/auth/login"

get() { curl --silent --fail --cookie "$jar" "$base$1"; }
day() { TZ=Pacific/Auckland jq --null-input --raw-output "now + 86400 * $1 | localtime | strftime(\"%Y-%m-%d\")"; }

today="$(day 0)"
quarter="from=$(day -90)&to=$today"
from="$(day 1)T08:00"
to="$(day 3)T17:00"
branch="$(get '/api/branches?pageSize=100' | jq '.items[] | select(.code == "AKL01") | .id')"
product="$(get "/api/availability/search?branchId=$branch&from=$from&to=$to&pageSize=100" | jq '.items | max_by(.inService) | .productId')"
order="$(get "/api/orders?branchId=$branch&status=OnRent&pageSize=1" | jq '.items[0].id')"
# A word of the order's customer's name, the end of its number, and one of its branch's serial numbers.
customer="$(get "/api/orders/$order" | jq --raw-output '.customer.name' | cut -d' ' -f1)"
number="$(get "/api/orders/$order" | jq --raw-output '.number')"
serial="$(get "/api/assets?branchId=$branch&pageSize=1" | jq --raw-output '.items[0].serialNumber')"

# M18: the public reads for a page of 24 products at Auckland, for a Wednesday to a Friday that is open:
# the first Wednesday from two days ahead whose Friday the branch is open on too, past any holidays.
dates="$(get "/api/branches/$branch/calendar?from=$(day 2)&to=$(day 60)" | jq --raw-output '
  . as $days
  | first(range(length - 2)
      | select(($days[.].date + "T00:00:00Z" | fromdate | gmtime | strftime("%u")) == "3"
          and $days[.].isOpen and $days[. + 2].isOpen)
      | "\($days[.].date) \($days[. + 2].date)")')"
[ -n "$dates" ] || { echo "No open Wednesday to Friday in the next 60 days." >&2; exit 1; }
public_from="${dates% *}T08:00"
public_to="${dates#* }T17:00"
branch_slug="$(get '/api/public/branches' | jq --raw-output '.[] | select(.name == "Auckland") | .slug')"
page_products="$(get '/api/public/products?pageSize=24' | jq --raw-output '[.items[].slug | "product=" + .] | join("&")')"
product_slug="$(get "/api/products/$product" | jq --raw-output '.slug')"

time_it() {
  curl --silent --fail --cookie "$jar" --output /dev/null --write-out '%{time_total}' "$base$1"
}

measure() {
  local name="$1" path="$2" times=()
  for _ in $(seq 1 "$runs"); do
    times+=("$(time_it "$path")")
  done
  printf '%s\n' "${times[@]}" | sort -n | awk -v name="$name" '
    { t[NR] = $1 * 1000 }
    END { printf "%-34s median %6.1f ms   slowest %6.1f ms\n", name, t[int((NR + 1) / 2)], t[NR] }'
}

# Each request as "name|path".
requests=(
  "Availability search|/api/availability/search?branchId=$branch&from=$from&to=$to"
  "Availability search, 'loader'|/api/availability/search?branchId=$branch&q=loader&from=$from&to=$to"
  "Availability count|/api/availability?branchId=$branch&productId=$product&from=$from&to=$to"
  "Availability calendar|/api/availability/calendar?branchId=$branch&productId=$product&month=${today:0:7}"
  "Availability timeline, 14 days|/api/availability/timeline?branchId=$branch&productId=$product&from=${today}T00:00&to=$(day 14)T00:00"
  "Orders, all branches|/api/orders"
  "Orders, branch|/api/orders?branchId=$branch"
  "Orders, branch, reserved|/api/orders?branchId=$branch&status=Reserved"
  "Orders, branch, page 50|/api/orders?branchId=$branch&page=50"
  "Orders, search by customer|/api/orders?q=$customer"
  "Orders, search by number|/api/orders?q=${number: -6}"
  "Orders, search, nothing found|/api/orders?q=no-such-order"
  "Assets, search by serial number|/api/assets?q=$serial"
  "Assets, search, nothing found|/api/assets?q=no-such-asset"
  "Order|/api/orders/$order"
  "Branch board, today|/api/branches/$branch/board?date=$today"
  "Utilisation, branch, a quarter|/api/reports/utilisation?branchId=$branch&$quarter&pageSize=100"
  "Utilisation, all branches, a quarter|/api/reports/utilisation?$quarter&pageSize=100"
  "Revenue, branch, a quarter|/api/reports/revenue?branchId=$branch&$quarter"
  "Revenue, all branches, a quarter|/api/reports/revenue?$quarter"
  "Receivables, branch|/api/reports/receivables?branchId=$branch"
  "Receivables, all branches|/api/reports/receivables"
  "Service due, branch, 14 days|/api/branches/$branch/service-due?within=14"
  "Service due, branch, 60 days|/api/branches/$branch/service-due?within=60"
  "Repairs, branch, open|/api/branches/$branch/repairs?status=Open&pageSize=100"
  "Repairs, branch, closed|/api/branches/$branch/repairs?status=Closed&pageSize=100"
  "Repairs report, branch, a quarter|/api/reports/repairs?branchId=$branch&$quarter"
  "Repairs report, all branches, a quarter|/api/reports/repairs?$quarter"
  "Public rates, 24 products|/api/public/rates?$page_products"
  "Public bands, 24 products|/api/public/availability/products?branch=$branch_slug&from=$public_from&to=$public_to&$page_products"
  "Public alternatives|/api/public/availability/alternatives?branch=$branch_slug&product=$product_slug&quantity=1&from=$public_from&to=$public_to"
  "Public search, 'excavator'|/api/public/products?q=excavator&pageSize=24"
  "Public search, nothing found|/api/public/products?q=no-such-product&pageSize=24"
  "Public search, free only|/api/public/availability/search?branch=$branch_slug&from=$public_from&to=$public_to&pageSize=24"
  "Public search, free, 'excavator'|/api/public/availability/search?branch=$branch_slug&from=$public_from&to=$public_to&q=excavator&pageSize=24"
)

echo "Branch $branch (AKL01), product $product, order $order, '$customer', $runs runs each after as many to warm up"
for request in "${requests[@]}"; do
  for _ in $(seq 1 "$runs"); do
    time_it "${request#*|}" > /dev/null
  done
done
for request in "${requests[@]}"; do
  measure "${request%%|*}" "${request#*|}"
done
