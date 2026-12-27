# Stock Playground: project report

## What the exchange simulates

Stock Playground lets students follow shares from a company's first public offering (IPO) to trades between investors. A company submits an offering, an officer reviews it, and investors request shares while it is open. At allotment, successful applicants receive holdings and unused application money is returned. Once a stock is listed, investors trade with one another rather than buying from the company. An admin manages users and listings. All balances, shares, and payments are simulated.

## Where the data lives

The React interface sends requests to a .NET API backed by PostgreSQL. The diagram shows the core records and their logical relationships. The wallet is **not a separate table**: `User.WalletBalance` is spendable cash, while `Order.ReservedCash` tracks cash set aside for an open buy.

```mermaid
erDiagram
    User ||--o{ Deposit : receives
    User ||--o{ LedgerEntry : has
    User ||--o{ Ipo : submits
    Ipo ||--o{ IpoApplication : receives
    User ||--o{ IpoApplication : applies
    User ||--o{ Holding : owns
    Stock ||--o{ Holding : identifies
    User ||--o{ Order : places
    Stock ||--o{ Order : identifies
    Order ||--o{ Trade : "buy order"
    Order ||--o{ Trade : "sell order"
    Stock ||--o{ Trade : identifies
```

An **order** records what one investor wants to buy or sell. A **trade** records what actually changed hands: one buy order, one sell order, a quantity, and a price. One order can therefore appear in several trades. A **holding** summarizes one investor's shares in one stock and their average purchase cost. A **ledger entry** records a wallet event, such as a purchase or sale.

## How an order becomes a trade

1. **Check the order.** A limit buy reserves the quantity times its maximum price; a seller must have enough shares not already offered for sale. A new limit order that meets or crosses the investor's own opposite order is rejected. The earlier order stays open.
2. **Choose the counterparty.** A buy meets the cheapest eligible sell; a sell meets the highest eligible buy. At the same price, the earlier order goes first. The order already waiting sets the trade price. Each trade takes the smaller of the two remaining quantities.
3. **Settle the fill.** Cash goes to the seller, shares go to the buyer, and the trade price becomes the stock's current price. The API does this in one transaction. It locks the stock's order book so concurrent orders can't fill the same shares twice, and locks affected wallets in user-ID order so transactions take those locks consistently.
4. **Handle the remainder.** Unfilled limit orders can wait for another match. Market orders never wait: they trade immediately within a protective limit (at most 5% above the current quote for a buy, or at most 5% below it for a sell). Any unspent reservation is returned.

**Example: a partial fill at a better price.** An investor starts with Rs. 1,000 and places a limit buy for 10 shares at Rs. 100 each. Another investor already offers 4 at Rs. 98, with no other sellers available.

| After this step | Spendable cash | Cash reserved | Shares bought |
|---|---:|---:|---:|
| Reserve 10 × Rs. 100 | Rs. 0 | Rs. 1,000 | 0 |
| Buy 4 at the waiting seller's Rs. 98 | Rs. 8 | Rs. 600 | 4 |
| Cancel the remaining 6 | Rs. 608 | Rs. 0 | 4 |

The seller receives Rs. 392. The buyer immediately gets back the Rs. 8 difference on the four filled shares. Cancellation releases **only** the Rs. 600 still reserved; it does not undo the trade.

See the [domain entities](../backend/src/StockExchange.Domain/Entities/) for the records and [TradingService](../backend/src/StockExchange.Application/Services/TradingService.cs) for the matching and settlement rules.
