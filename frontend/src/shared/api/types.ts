// The shared data shapes and the logged-in user store.

export type Role = 'Admin' | 'Officer' | 'Investor' | 'Company'

export interface User {
  id: number
  fullName: string
  email: string
  role: Role
  walletBalance: number
  joinedAt: string
  isBot: boolean
  isAutomated: boolean
}

export interface Stock {
  id: number
  symbol: string
  companyName: string
  sector: string
  currentPrice: number
  previousClose: number
  changePercent: number
  totalShares: number
  volumeToday: number
  dayHigh: number | null
  dayLow: number | null
}

export interface Order {
  id: number
  stockId: number
  symbol: string
  side: 'Buy' | 'Sell'
  type: 'Market' | 'Limit'
  status: 'Open' | 'PartiallyFilled' | 'Filled' | 'Cancelled'
  quantity: number
  filledQuantity: number
  limitPrice: number
  filledAmount: number
  createdAt: string
}

export interface Trade {
  id: number
  stockId: number
  symbol: string
  quantity: number
  price: number
  totalValue: number
  buyerName: string
  sellerName: string
  side: 'Buy' | 'Sell'
  tradedAt: string
}

export interface Holding {
  stockId: number
  symbol: string
  companyName: string
  quantity: number
  averageBuyPrice: number
  currentPrice: number
  currentValue: number
  profitLoss: number
}

export interface Portfolio {
  totalValue: number
  totalProfitLoss: number
  totalProfitLossPercent: number
  realizedProfitLoss: number
  unrealizedProfitLoss: number
  salesWithoutCostBasis: number
  holdings: Holding[]
}

export interface WatchlistItem {
  id: number
  stockId: number
  symbol: string
  companyName: string
  currentPrice: number
  changePercent: number
}

export interface LedgerEntry {
  id: number
  type: string
  description: string
  amount: number
  balanceAfter: number
  referenceId: string
  happenedAt: string
}

export interface Deposit {
  id: number
  amount: number
  method: string
  status: string
  referenceId: string
  madeAt: string
}

export interface Wallet {
  balance: number
  deposits: Deposit[]
}

/** The official eSewa ePay sandbox form; keys are signed server-side. */
export interface SandboxPaymentForm {
  attemptId: number
  formUrl: string
  fields: Record<string, string>
}

export interface SandboxPaymentRedirect { attemptId: number; paymentUrl: string }
export interface PaymentProviderOption { provider: string; enabled: boolean; message: string }
export interface PaymentProviders { providers: PaymentProviderOption[] }
export interface PaymentAttempt {
  id: number
  provider: string
  amount: number
  status: string
  createdAt: string
  lastCheckedAt: string | null
  statusChecksRemaining: number
}
export interface PaymentCheckResult {
  attemptId: number
  provider: string
  amount: number
  status: string
  message: string
}

export interface Ipo {
  id: number
  companyName: string
  symbol: string
  sector: string
  description: string
  contactEmail: string
  contactPhone: string
  totalShares: number
  sharesApplied: number
  pricePerShare: number
  status: 'Submitted' | 'Upcoming' | 'Rejected' | 'Open' | 'Allotted' | 'Closed'
  submittedAt: string
  proposedOpenDate: string
  openDate: string | null
  openedAt: string | null
  allottedAt: string | null
  rejectionReason: string
  mySharesRequested: number
  mySharesAllotted: number
  myApplicationStatus: string
}

export interface OrderBookLevel { price: number; quantity: number }
export interface OrderBook {
  stockId: number
  symbol: string
  currentPrice: number
  buys: OrderBookLevel[]
  sells: OrderBookLevel[]
}

export interface PricePoint { price: number; recordedAt: string }
export interface NewsItem { headline: string; createdAt: string }
export interface LeaderboardRow { userId: number; fullName: string; cash: number; sharesValue: number; totalWealth: number; score: number }
export interface EquityPoint { at: string; value: number }

export interface DashboardStats {
  totalUsers: number
  totalInvestors: number
  totalStocks: number
  openIpos: number
  ordersToday: number
  tradesToday: number
  tradedValueToday: number
  pendingOrders: number
}

export interface IpoApplicationRow {
  id: number
  applicant: string
  sharesRequested: number
  sharesAllotted: number
  amountPaid: number
  status: string
  appliedAt: string
}

export interface AllotResult {
  ipoId: number
  symbol: string
  applicationsProcessed: number
  allottedInvestors: number
  sharesAllotted: number
  refundedAmount: number
}

export interface LoginResult { token: string; user: User }
