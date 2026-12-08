#!/usr/bin/env bash
# Books an online order against Stripe's test mode (M14), by hand. It starts the API with Stripe as
# its payment provider and the Stripe CLI passing Stripe's events on to the API's webhook. It signs
# in as the seeded storefront customer, places an order through the API, and prints the deposit's
# checkout address. Pay there with Stripe's test card, 4242 4242 4242 4242, any future expiry date
# and any CVC. The script waits for the webhook to record the deposit paid, then cancels the order
# and waits for the deposit job to refund it. CI never runs it, and it stores no key: the keys come
# from the environment and from the Stripe CLI.
#
# Needs: the .NET SDK, curl, jq, the Stripe CLI signed in to your Stripe account (stripe login),
# and the development database migrated and seeded (see the README). In the environment:
#   STRIPE_SECRET_KEY   a test-mode secret or restricted key (sk_test_... or rk_test_...)
#   DEMO_PASSWORD       the seeded logins' password
# Optional:
#   DEMO_PORT           the API's port (default 5189)
#   DEMO_SITE_URL       the storefront the checkout page returns to (default http://localhost:5190);
#                       it may be left stopped
#   DEMO_PICKUP_DATE    the first day to try for the pickup, yyyy-mm-dd (default 14 days ahead)
# Other settings, such as ConnectionStrings__RentalMimic, pass through to the API as usual.
#
# --check-with-fake runs the same steps with the fake provider instead, without Stripe or its
# CLI, and pays on the fake's test page through the API. It checks the script itself.
set -euo pipefail
cd "$(dirname "$0")/.."

fake=false
case "${1:-}" in
  --check-with-fake) fake=true ;;
  "") ;;
  *)
    echo "Usage: $0 [--check-with-fake]" >&2
    exit 2
    ;;
esac

port="${DEMO_PORT:-5189}"
api="http://localhost:$port"
site="${DEMO_SITE_URL:-http://localhost:5190}"
customer="accounts@totara-earthworks.example"

need() {
  command -v "$1" >/dev/null || {
    echo "$1 is needed: $2" >&2
    exit 1
  }
}
need dotnet "install the .NET SDK"
need curl "install curl"
need jq "install jq"
if [[ -z "${DEMO_PASSWORD:-}" ]]; then
  echo "Set DEMO_PASSWORD to the seeded logins' password." >&2
  exit 1
fi

work="$(mktemp -d)"
pids=()
cleanup() {
  for pid in "${pids[@]}"; do
    kill "$pid" 2>/dev/null || true
  done
  wait 2>/dev/null || true
  rm -rf "$work"
}
trap cleanup EXIT

if $fake; then
  provider=(Payments__Provider=Fake)
else
  need stripe "install the Stripe CLI and run stripe login"
  case "${STRIPE_SECRET_KEY:-}" in
    sk_test_* | rk_test_*) ;;
    *)
      echo "Set STRIPE_SECRET_KEY to a Stripe test-mode key (sk_test_ or rk_test_). Live keys are refused." >&2
      exit 1
      ;;
  esac

  # The CLI reads the key from STRIPE_API_KEY, so it never shows in the process list.
  export STRIPE_API_KEY="$STRIPE_SECRET_KEY"
  webhook_secret="$(stripe listen --print-secret)"
  stripe listen --forward-to "$api/api/hooks/stripe" --events checkout.session.completed,charge.refunded \
    >"$work/stripe.log" 2>&1 &
  pids+=("$!")
  provider=(
    Payments__Provider=Stripe
    Payments__Stripe__SecretKey="$STRIPE_SECRET_KEY"
    Payments__Stripe__WebhookSecret="$webhook_secret"
  )
fi

echo "Starting the API on $api with the $($fake && echo fake || echo Stripe) provider; its log is in $work/api.log..."
env "${provider[@]}" \
  ASPNETCORE_ENVIRONMENT="${ASPNETCORE_ENVIRONMENT:-Development}" \
  ASPNETCORE_URLS="$api" \
  Email__SiteUrl="$site" \
  dotnet run --project backend/src/RentalMimic.Api --no-launch-profile >"$work/api.log" 2>&1 &
api_pid="$!"
pids+=("$api_pid")
# The first run builds the API, which can take a few minutes.
for _ in $(seq 1 150); do
  if curl --silent --fail --output /dev/null "$api/api/health" || ! kill -0 "$api_pid" 2>/dev/null; then
    break
  fi
  sleep 2
done
curl --silent --fail --output /dev/null "$api/api/health" || {
  echo "The API did not start; the end of its log:" >&2
  tail -20 "$work/api.log" >&2
  exit 1
}

jar="$work/cookies"
# Calls the API as the signed-in customer: method, path, then curl's own arguments. Fails on an
# error status and prints the body.
call() {
  local method="$1" path="$2"
  shift 2
  curl --silent --show-error --fail-with-body --cookie "$jar" --cookie-jar "$jar" \
    --request "$method" --header 'Content-Type: application/json' "$@" "$api$path"
}

new_key() { uuidgen 2>/dev/null || cat /proc/sys/kernel/random/uuid; }

# A date some days after another, both yyyy-mm-dd, with BSD or GNU date.
days_after() {
  date -j -v+"$2"d -f %F "$1" +%F 2>/dev/null || date -d "$1 + $2 days" +%F
}

echo "Signing in as $customer..."
jq --null-input --arg email "$customer" --arg password "$DEMO_PASSWORD" '{email: $email, password: $password}' |
  call POST /api/shop/auth/login --data @- >/dev/null

# The first product, by name, that Auckland has free and priced, on the first day that has one.
first_day="${DEMO_PICKUP_DATE:-$(days_after "$(date +%F)" 14)}"
products="$(call GET '/api/public/products?pageSize=100' | jq --raw-output '.items[].slug')"
product="" from="" to=""
for offset in 0 1 2 3 4 5 6; do
  day="$(days_after "$first_day" "$offset")"
  for slug in $products; do
    answer="$(call GET "/api/public/availability?branch=auckland&product=$slug&quantity=1&from=${day}T09:00&to=$(days_after "$day" 2)T15:00" 2>/dev/null || true)"
    if [[ "$(jq --raw-output '.band' <<<"$answer" 2>/dev/null)" == Available && "$(jq '.price != null' <<<"$answer")" == true ]]; then
      product="$slug" from="${day}T09:00" to="$(days_after "$day" 2)T15:00"
      break 2
    fi
  done
done
if [[ -z "$product" ]]; then
  echo "Auckland has nothing free and priced in the week from $first_day; set DEMO_PICKUP_DATE." >&2
  exit 1
fi

echo "Booking $product at Auckland, $from to $to..."
cart="$(jq --null-input --arg product "$product" --arg from "$from" --arg to "$to" \
  '{product: $product, quantity: 1, branch: "auckland", pickupAt: $from, returnAt: $to}' |
  call POST /api/shop/cart/lines --data @-)"
order="$(jq '{expectedTotal: .price.total.amount}' <<<"$cart" |
  call POST /api/shop/orders --data @- \
    --header "If-Match: \"$(jq --raw-output '.version' <<<"$cart")\"" --header "Idempotency-Key: $(new_key)")"
number="$(jq --raw-output '.number' <<<"$order")"
deposit="$(jq --raw-output '"\(.deposit.amount.amount) \(.deposit.amount.currency)"' <<<"$order")"
checkout="$(jq --raw-output '.deposit.checkoutUrl // empty' <<<"$order")"
echo "Order $number is reserved: total $(jq --raw-output '.total.amount' <<<"$order"), deposit $deposit."
if [[ -z "$checkout" ]]; then
  echo "It has no checkout address: the provider could not be reached. See $work/api.log." >&2
  exit 1
fi

if $fake; then
  call POST "/api/shop/fake-checkout/${checkout##*/}/pay" >/dev/null
  echo "Paid on the fake provider's test page."
else
  echo
  echo "Pay the deposit on Stripe's test checkout page:"
  echo "  $checkout"
  echo "Use the card 4242 4242 4242 4242, any future expiry date and any CVC."
  echo
fi

# Waits until the order's deposit has this status, for up to this many seconds.
wait_for() {
  local want="$1" seconds="$2" status=""
  for _ in $(seq 1 $((seconds / 5))); do
    status="$(call GET "/api/shop/orders/$number" | jq --raw-output '.deposit.status')"
    if [[ "$status" == "$want" ]]; then
      return 0
    fi
    sleep 5
  done
  echo "The deposit is still $status after $seconds seconds. See $work/api.log." >&2
  exit 1
}

echo "Waiting for the provider's event to record the deposit paid..."
wait_for Paid 900
echo "The deposit is paid. Cancelling the order online..."
version="$(call GET "/api/shop/orders/$number" | jq --raw-output '.version')"
call POST "/api/shop/orders/$number/cancel" --header "If-Match: \"$version\"" >/dev/null
echo "Cancelled. Waiting for the deposit job to refund the deposit, which it does within a minute..."
wait_for Refunded 300
echo "Refunded: order $number's deposit of $deposit went back to the card."
$fake || echo "Stripe's dashboard, in test mode, shows the payment and its refund."
