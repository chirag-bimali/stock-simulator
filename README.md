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

## Demo accounts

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

```bash
# backend
cd backend && /home/ubuntu/.dotnet/dotnet run --project src/StockExchange.Api

# frontend
cd frontend && npm run dev
```

## Database

PostgreSQL database `stock_exchange`, user `stockapp`, password `stockapp`, on `127.0.0.1:5432`.
Tables and demo data are created automatically the first time the API starts.

## How trading works

1. A buy and a sell order meet in the order book.
2. The resting order sets the price; a buy meets the cheapest seller, a sell meets the highest buyer.
3. Buyers have their cash held while their order waits; cancelling returns it.

## Bots and candlestick chart

- Price movement comes from real trades only. Four bot accounts trade through the same matching engine every 4 seconds:
  - **Market Maker Bot** keeps a buy and a sell quote around the current price.
  - **Momentum Bot** buys when the price is above its recent average, sells when below.
  - **Contrarian Bot** does the opposite: buys dips, sells rallies.
  - **Noise Trader Bot** places small random market and limit orders.
- Bots appear in the order book and in the trade list like any other user, and the admin Users page marks them with a `bot` tag.
- The Market page shows a **candlestick chart**: each candle is 30 seconds of trading (open, high, low, close) built from real trades, with a volume bar at the bottom.
  API: `/api/market/stocks/{id}/candles?seconds=30&count=60` (live-follow tail); `/api/market/stocks/{id}/candle-history?seconds=60&count=72&before=<exclusive UTC boundary>` (bounded executed-trade range, including empty slots and a same-stock prior-trade cursor).

## Wallet deposits (eSewa ePay v2)

Money is added in two pretend ways:

1. **eSewa ePay v2** — follows eSewa's official ePay v2 documentation (`developer.esewa.com.np/pages/Epay-V2`):
   - the backend signs `total_amount,transaction_uuid,product_code` with HMAC-SHA256 (Base64) using the sandbox secret key,
   - the browser POSTs the signed form (`amount, tax_amount, total_amount, transaction_uuid, product_code, product_service_charge, product_delivery_charge, success_url, failure_url, signed_field_names, signature`),
   - eSewa returns the shopper to `success_url?data=<Base64 JSON>`; the backend verifies the signature, checks `status=COMPLETE`, the amount and the product code, calls the status check endpoint, and credits the wallet once (transaction id = receipt number).
   - Because eSewa's sandbox host was not reachable from this server, the app ships its own **test gateway** that speaks the same protocol: `/api/esewa-gateway/checkout` (eSewa-style page) and `/api/payments/esewa/status`. Sandbox test login: eSewa ID `9806800001`, password `Nepal@123`, MPIN `1122`, token `123456`.
   - To switch to the real sandbox later, set `Esewa:FormUrl` / `Esewa:StatusUrl` in appsettings (or env) to `https://rc-epay.esewa.com.np/api/epay/main/v2/form` and `https://rc.esewa.com.np/api/epay/transaction/status/`; the secret key and product code stay `EPAYTEST` / sandbox key.
2. **Bank transfer** — a simple mock transfer that adds the exact amount entered.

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
