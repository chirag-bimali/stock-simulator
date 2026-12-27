# Optional Python trading bots

The exchange's four built-in bots run inside the API. These Python bots are separate: each runs in its own container, trades for one dedicated investor, and can apply for IPOs. You don't need them to run the exchange.

## Run the tests without starting a bot

From the repository root on Linux with Python 3.11 or later:

```bash
python3 -B -m unittest discover -s market_bots/tests -v
python3 -B -m market_bots.worker --check --config market_bots/example.json maker-a
```

The first command runs the same fixture tests as CI. The second validates the example settings. Neither needs credentials, Docker, or a running exchange.

## Try one bot in a disposable test exchange

Use the following steps only for a separately approved test project with its **own database and volume**. If you haven't set one up, follow the [fresh database guide](../docs/COMPOSE_DEPLOYMENT.md#fresh-database-new-empty-target) first. Use a separate checkout for the rehearsal so its local config, secrets, and stop flags don't overlap another fleet's.

### 1. Create and fund the test investor

Register a new investor in the **test exchange**. In **Admin → Users**, confirm the email and choose **Mark automated**, then **Grant funds**. For example, grant Rs. 10,000: the example bot keeps Rs. 2,000 in reserve and can spend the rest. The worker can't top itself up, and this account won't appear on the human leaderboard.

### 2. Tell the worker which account to use

In the rehearsal checkout, from the repository root:

```bash
mkdir -p market_bots/local/{secrets,control}
cp market_bots/example.json market_bots/local/fleet.json
touch market_bots/local/control/STOP
```

Edit `market_bots/local/fleet.json`. In `workers`, keep just `maker-a`. Replace its placeholder `id` and `email` with the test investor's numeric ID and exact lowercase email (available from `/api/auth/me` when signed in as that investor). Leave `defaults` in place. Don't share this account with a person or another worker.

Save **only the investor's password** in `market_bots/local/secrets/maker-a`. Restrict access to the operator and the container user (`10001:10001`); a file readable only by a different host UID won't work. Keep passwords out of the config and terminal arguments. `local/` is ignored by Git.

### 3. Check the target and start paused

In Bash, replace the path below with the **test project's private env file**. Use a shell without production Compose or database variables exported; shell variables can override the file.

```bash
test_env=/absolute/path/to/rehearsal.env
python3 -B -m market_bots.fleet market_bots/local/fleet.json > market_bots/local/overlay.json
bot_compose=(docker compose --env-file "$test_env" -f compose.yaml -f market_bots/local/overlay.json --profile python-market-bots)
"${bot_compose[@]}" config --services
"${bot_compose[@]}" ps
```

Expect `db`, `api`, `web`, and `bot-maker-a` in the service list. Check the running container names and the env file's project and database volume against the disposable deployment. The worker connects to `api:5080`; it cannot tell which database is behind that name.

```bash
"${bot_compose[@]}" up -d --build bot-maker-a
"${bot_compose[@]}" logs --tail=20 bot-maker-a
```

Compose may recreate the **test API** to attach the worker network. With `STOP` present, wait for `maker-a: stopped`. If it reports an error, leave the flag in place and check the account details, secret permissions, and API readiness.

### 4. Allow trading, then stop cleanly

```bash
rm market_bots/local/control/STOP
"${bot_compose[@]}" logs -f bot-maker-a
```

The worker can now place limit orders or apply for an IPO. `idle` is normal if nothing meets its settings. Ctrl+C exits the log view; the worker keeps running.

```bash
touch market_bots/local/control/STOP
"${bot_compose[@]}" logs -f --since=1m bot-maker-a
```

Wait for a **new** `maker-a: stopped` after setting the flag, then press Ctrl+C and run:

```bash
"${bot_compose[@]}" stop bot-maker-a
```

The flag lets the worker cancel orders it knows it placed. Stopping the container first leaves open orders in the book. Filled trades and submitted IPO applications stay in place. For multiple workers, `STOP` pauses all of them; `STOP-maker-a` pauses just that one.

## Stop and investigate

- **`quarantined` or a loss stop:** Leave `STOP` set. Compare the dedicated account's orders, trades, and wallet with the worker's journal. A lost response can mean an order was accepted and already filled. Don't retry it or clear the journal to restart trading.
- **Keep the state volumes:** `/state` records the account's orders; `/plans` records shared IPO quotas. Keep both with their original test database. Don't delete them, copy them to another project, or restore just one to resume.
- **Upgrading older workers:** Stop and drain them before changing the API or marking accounts. Follow the [N1 database instructions](../docs/COMPOSE_DEPLOYMENT.md#schema-prerequisite-for-automated-investor-accounts-n1), remove `initial_deposit`, `topup`, and `max_topups` from local configs, then regenerate the overlay and rebuild. Keep existing journals. An unresolved funding request stays quarantined; it won't be retried.

## Adjust the example

[`example.json`](example.json) lists the defaults. Money limits are in virtual rupees, quantities in whole shares, and timings in seconds. Override a setting on one worker to change only that account.

| To change… | Settings |
| --- | --- |
| Cash kept aside and when to stop after losses | `reserve`, `max_loss` (measured from peak equity after adjusting for funding) |
| Position size, order size/value, and open order count | `max_position`, `order_shares`, `order_value`, `max_orders` |
| Time between decisions, quote lifetime, and maximum data age | `interval`, `order_ttl`, `snapshot_age`, `price_age` |
| Trading style | `strategy`: `maker`, `long-term`, `trend`, `bargain`, or `occasional` |
| IPO requests | `maker_percent` and `regular_percent` divide the request budget between groups; `ipo_shares` limits each worker's request (`0` opts out). A request doesn't guarantee allotment. |
