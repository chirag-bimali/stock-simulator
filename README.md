# Stock Playground

A pretend stock exchange for a college project. No real money: every rupee is virtual.

## What is inside

- **backend/** — .NET 8, clean architecture (Domain, Application, Infrastructure, Api) with PostgreSQL
- **frontend/** — React + TypeScript, TanStack Router, feature-sliced folders, Tailwind CSS

## Four roles

| Role | Where | What they can do |
| --- | --- | --- |
| Admin | `/admin` | Everything: overview, users, stocks, all orders/trades, currency |
| Officer | `/officer` | Review IPO applications (verify or reject), open early, run the allotment |
| Company | `/company` | Submit an IPO application, edit it while not verified, follow its status |
| Investor | `/investor` | Trade shares, apply for IPOs, wallet, portfolio, watchlist, leaderboard |

Public sign-up offers Investor and Company. To create an exchange officer, sign in
as Admin and open **Users → Create exchange officer**. The officer can then sign in
with the email and password you set.

## Local Development demo accounts

These logins are seeded only for an unmanaged API in `Development`. Fresh production
databases seed the trading bots and one private administrator. For an existing
deployment, follow [the demo account upgrade](docs/COMPOSE_DEPLOYMENT.md#existing-demo-accounts).

- Admin: `admin@exchange.test` / `admin123`
- Officer: `officer@exchange.test` / `officer123`
- Company: `company@exchange.test` / `company123`
- Investor: `investor@exchange.test` / `investor123`
- Second investor: `sita@exchange.test` / `investor123`

## IPO workflow

1. A **company representative** fills in the company details (name, symbol, sector, description,
   shares on offer, price per share, proposed opening date, contact email and phone) and submits an application.
   It starts as `Submitted`; only the company and the officer can see it.
2. The company can edit it while it is `Submitted` or `Rejected`. A `Rejected` application goes back
   to `Submitted` when the company edits and resends it.
3. The **officer** reviews the application: can change any field and the opening date, then either
   verifies it or rejects it with a written reason.
4. Verified applications become `Upcoming` and show to investors with their opening date (no applying yet).
   The company's copy is read-only from then on.
5. When the opening date arrives (checked every 5 seconds), the IPO opens automatically; the officer can
   also press **Open now**. An approval with today's or a past date opens it immediately.
6. While `Open`, investors apply and the officer runs **Allot** (or **Close** without allotment).
   The company sees a read-only summary of shares applied for and the result.

One active application per symbol (Submitted, Upcoming or Open) is allowed; symbols already listed are refused.
API: `/api/company/applications` (submit, list, edit), `/api/officer/ipos/{id}/approve|reject|release|allot|close`.

## Running it

Both servers are already running on the `mystic` server:

- API: `http://127.0.0.1:5080` (Swagger at `/swagger`)
- Web app: `http://127.0.0.1:5173`

To start them again from the project folder:

The API requires a private login signing key. For direct development runs, set
`Jwt__Secret` in your shell (for example, `export Jwt__Secret="$(openssl rand -hex 32)"`
in Bash). For Compose, store the generated value once in the project’s ignored
`.env` as `Jwt__Secret`. Keep it across restarts; replacing it signs everyone out.

```bash
# backend
cd backend && /home/ubuntu/.dotnet/dotnet run --project src/StockExchange.Api

# frontend
cd frontend && npm run dev
```

For Windows prerequisites and local setup, see the [Windows setup guide](docs/WINDOWS_SETUP.md). For the isolated Compose database provisioning and gated app-only delivery process, see [Compose deployment operations](docs/COMPOSE_DEPLOYMENT.md).

## Backend regression tests

From the repository root, run `dotnet test backend/StockExchange.sln` to check order
refunds (B1), market-order price limits (B2), portfolio realized and unrealized
P&L (B6), four-decimal average purchase costs (B7), self-crossing limit orders
(B8), and public officer signup (S1).
Add `--list-tests` to list the cases without running them.

Run as a non-root user on Linux with .NET 8 and PostgreSQL 14+ server tools
installed (`pg_config` on PATH). The tests start and remove a private PostgreSQL
cluster using a Unix socket. No running application, Compose stack, or `.env` is needed.

## Database

PostgreSQL database `stock_exchange`, user `stockapp`, password `stockapp`, on `127.0.0.1:5432`.
Tables and demo data are created automatically the first time the API starts.

## How trading works

1. A buy and a sell order meet in the order book.
2. The resting order sets the price; a buy meets the cheapest seller, a sell meets the highest buyer.
3. Buyers have their cash held while their order waits; cancelling returns it.
   A new limit order is rejected if its price meets or crosses your own open order on the opposite side of the same stock. Your earlier order stays in the book.
4. A market buy can pay up to 5% above the last price when placed; a market sell can accept up to 5% below it. The exchange reserves cash at the buy ceiling, fills any eligible shares, and releases unused cash immediately. The guard applies to bots and people. Limit orders keep the price their owner sets.

For the separate opt-in Python investor fleet, its offline checks and disposable rehearsal requirements, see [Python investors](market_bots/README.md). It does not replace the built-in bots.

## Bots and candlestick chart

- Price movement comes from real trades only. Four bot accounts trade through the same matching engine every 4 seconds:
  - **Market Maker Bot** keeps a buy and a sell quote around the current price.
  - **Momentum Bot** buys when the price is above its recent average, sells when below.
  - **Contrarian Bot** does the opposite: buys dips, sells rallies.
  - **Noise Trader Bot** places small random market and limit orders.
- Bots appear in the order book and in the trade list like any other user, and the admin Users page marks them with a `bot` tag.
- The Market page shows a **candlestick chart**: each candle is 30 seconds of trading (open, high, low, close) built from real trades, with a volume bar at the bottom.
  API: `/api/market/stocks/{id}/candles?seconds=30&count=60` (live-follow tail); `/api/market/stocks/{id}/candle-history?seconds=60&count=72&before=<exclusive UTC boundary>` (bounded executed-trade range, including empty slots and a same-stock prior-trade cursor).

### Fictional IPO expansion rehearsal (opt-in, isolated only)

The new expansion worker is **OFF by default** (`FictionalExpansion:Enabled=false`). When explicitly enabled against a private rehearsal database, it submits and opens two reserved fictional IPOs (`FEXP1`, `FEXP2`), provisions five zero-start simulated investors, records one mock `BankTransfer` deposit and ledger entry per investor, then uses the normal application, allotment/refund, and trading services. Default fixture values are 1,000 virtual units per applicant and 60 shares offered at 10 and 12; these are test fixtures, **not approved live funding or trading budgets**. No real company or investment is represented.

The expansion cohort can apply to and trade only its registered fictional IPO listings. Legacy bots and free-grant hooks are excluded from those listings, while expansion participants cannot apply to or trade other stocks or receive grant shares. The five-actor cap includes legacy bots with outstanding strategy orders and reserves slots for applicants; when occupied, new work is deferred without evicting or cancelling legacy orders. A bounded serial scheduler retains healthy, separated post-only maker quotes and uses the ordinary matching engine for directional orders; only matched trades create price points. Admin-only controls: `GET /api/admin/simulated-expansion/status` and `POST /api/admin/simulated-expansion/stop` (the latter drains only expansion-owned strategy orders).

The private regression rehearsal creates a disposable PostgreSQL cluster using a private Unix socket, 8 MB shared buffers, at most 12 connections, and no TCP listener. It does not read API settings or contact a shared database/service:

```bash
mkdir -p "$HOME/.cache/stock-playground-tests"
cd backend/tests/FictionalExpansion
TMPDIR="$HOME/.cache/stock-playground-tests" DOTNET=/path/to/dotnet ./run.sh
```

Run it only with the intended .NET 8 SDK and local PostgreSQL server tools installed. Do not enable the expansion against a live/shared exchange; no fixture value is a production budget.

## Wallet deposits (virtual-money sandbox checkouts)

Wallet funding is simulator money only. **No real money is charged or transferred.** Investors can choose:

1. **eSewa sandbox** — official ePay v2 form POST to `https://rc-epay.esewa.com.np/api/epay/main/v2/form`; server status verification uses `https://rc.esewa.com.np/api/epay/transaction/status/`.
2. **Khalti sandbox** — server-side KPG-2 initiate and lookup requests to `https://dev.khalti.com/api/v2/`; the browser is redirected only to Khalti's sandbox payment host.
3. **Mock bank transfer** — the only option accepted by the generic immediate-credit deposit endpoint. It adds virtual funds immediately and requires no real bank account.

Provider checkouts are disabled unless all required settings are valid. Configure these environment settings **on the API server only**; never put the provider keys in frontend configuration or source control:

- `Payments__ApiOrigin` — fixed public HTTPS API origin to receive provider callbacks.
- `Payments__FrontendOrigin` — fixed public HTTPS frontend origin for the wallet return page.
- `Payments__EsewaSecretKey` — official eSewa sandbox signing key.
- `Payments__KhaltiSecretKey` — `live_secret_key` from Khalti's sandbox merchant portal (not a production key).

Provider endpoints are constants in the server and cannot be changed to production. Missing or invalid settings leave the provider choice visible with a not-configured message and do not fall back to a local mock gateway.

A provider payment is saved as a pending attempt with the investor, provider, order and exact integer paisa amount. eSewa's signed callback is checked against its official status API; Khalti's callback `pidx` is checked with its official lookup API. Only a matching provider-confirmed completion can atomically create the deposit and ledger entry and credit the wallet. Timeouts and unknown/pending results never credit funds. Investors can check the same pending attempt up to eight times; they cannot check another investor's attempt.

Official sandbox references, test credentials, and merchant signup:

- eSewa ePay docs: <https://developer.esewa.com.np/pages/Epay>. Merchant registration / sandbox API access: <https://merchant.esewa.com.np/auth/register-merchant>. Test eSewa IDs `9711111111`, `9711111112`, and `9711111113`; password `Test@123`, MPIN `1122`, token `123456`.
- Khalti KPG-2 docs: <https://docs.khalti.com/khalti-epayment/>. Sandbox merchant signup: <https://develop-admin.khalti.com/#/join/merchant>. Test IDs `9800000000` through `9800000005`, MPIN `1111`, OTP `987654`.

Startup keeps `EnsureCreated` and runs additive, idempotent PostgreSQL upgrades for the payment-attempt/settlement tables and fictional-expansion tables plus `Orders.StrategyParticipantId`. The upgrades do not rewrite existing deposits, enum values, or other existing rows. The `backend/tests/PaymentsSandbox/run.sh` rehearsal uses a disposable private PostgreSQL cluster only; it is not a real-provider end-to-end test.

## Mobile and icons

- The three dashboards share one responsive shell: a sidebar on desktop and a hamburger slide-in menu on phones.
- Tables scroll sideways inside their card on narrow screens; summary tiles show two per row.
- Icons come from `lucide-react` (nav items, stat tiles, card headings, key buttons).

## Where things live

```
backend/src/
  StockExchange.Domain/        entities and enums (plain data)
  StockExchange.Application/   the rules: services + DTOs
  StockExchange.Infrastructure/ database connection, login tokens, demo data
  StockExchange.Api/           controllers (one per role area)

frontend/src/
  shared/      api client, types, helpers, small UI parts
  features/    auth, investor, officer, admin (each its own folder)
  app/router.tsx   all routes and role guards
```
