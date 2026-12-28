# Optional Python trading bots

A Python bot trades virtual shares and applies for IPOs using its own investor account.
It runs separately from the four built-in bots. You don't need it to run the exchange.

## Try one bot

1. Use a [test exchange with its own database](../docs/COMPOSE_DEPLOYMENT.md#fresh-database-new-empty-target). Register a new investor just for the bot.
2. In **Admin → Users**, select that investor, choose **Mark automated**, then **Grant funds** (for example, Rs. 10,000). The bot can't fund itself.
3. [Set up `maker-a`](OPERATIONS.md#2-tell-the-worker-which-account-to-use) with the investor's ID, email, and password file. Create the `STOP` flag so it starts paused.
4. [Select the test project and start the container](OPERATIONS.md#3-check-the-target-and-start-paused). Keep that Bash terminal open for the commands below.
5. Once the log says `maker-a: stopped`, run `rm market_bots/local/control/STOP` to allow trading.
6. To stop trading, run `touch market_bots/local/control/STOP`, then `"${bot_compose[@]}" logs -f --since=1m bot-maker-a`.
7. Wait for a **new** `maker-a: stopped` so the bot can cancel its open orders. Press Ctrl+C, then run `"${bot_compose[@]}" stop bot-maker-a`.

To run the tests without starting a bot: `python3 -B -m unittest discover -s market_bots/tests -v` from the repository root.

## Stop and investigate
For a stuck worker, an upgrade, or a change to trading limits, see the [operations guide](OPERATIONS.md#stop-and-investigate).
