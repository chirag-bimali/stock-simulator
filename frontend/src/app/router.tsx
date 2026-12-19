import { createRootRoute, createRoute, createRouter, Navigate, Outlet } from '@tanstack/react-router'
import { useApp } from '../shared/lib/appContext'
import LoginPage from '../features/auth/LoginPage'
import InvestorLayout from '../features/investor/InvestorLayout'
import InvestorDashboard from '../features/investor/pages/InvestorDashboard'
import MarketPage from '../features/investor/pages/MarketPage'
import IpoPage from '../features/investor/pages/IpoPage'
import IpoApplyPage from '../features/investor/pages/IpoApplyPage'
import PortfolioPage from '../features/investor/pages/PortfolioPage'
import OrdersPage from '../features/investor/pages/OrdersPage'
import WalletPage from '../features/investor/pages/WalletPage'
import LeaderboardPage from '../features/investor/pages/LeaderboardPage'
import OfficerLayout from '../features/officer/OfficerLayout'
import OfficerIpoPage from '../features/officer/OfficerIpoPage'
import CompanyLayout from '../features/company/CompanyLayout'
import CompanyIpoPage from '../features/company/CompanyIpoPage'
import AdminLayout from '../features/admin/AdminLayout'
import AdminOverviewPage from '../features/admin/AdminOverviewPage'
import AdminUsersPage from '../features/admin/AdminUsersPage'
import AdminStocksPage from '../features/admin/AdminStocksPage'
import AdminMarketPage from '../features/admin/AdminMarketPage'
import AdminSettingsPage from '../features/admin/AdminSettingsPage'
import type { Role } from '../shared/api/types'

// ---------- Route guards ----------
// Each role has its own corner of the app; these helpers send people to the right place.

function RequireRole({ role, children }: { role: Role; children: React.ReactNode }) {
  const { user } = useApp()
  if (!user) return <Navigate to="/login" />
  if (user.role !== role) return <Navigate to={homeFor(user.role)} />
  return <>{children}</>
}

function homeFor(role: Role): string {
  if (role === 'Admin') return '/admin'
  if (role === 'Officer') return '/officer'
  if (role === 'Company') return '/company'
  return '/investor'
}

function Home() {
  const { user } = useApp()
  if (!user) return <Navigate to="/login" />
  return <Navigate to={homeFor(user.role)} />
}

// ---------- Routes ----------

const rootRoute = createRootRoute({ component: () => <Outlet /> })

const loginRoute = createRoute({ getParentRoute: () => rootRoute, path: '/login', component: LoginPage })
const indexRoute = createRoute({ getParentRoute: () => rootRoute, path: '/', component: Home })

// Investor
const investorRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/investor',
  component: () => <RequireRole role="Investor"><InvestorLayout /></RequireRole>,
})
const investorIndex = createRoute({ getParentRoute: () => investorRoute, path: '/', component: InvestorDashboard })
const investorMarket = createRoute({ getParentRoute: () => investorRoute, path: '/market', component: MarketPage })
const investorIpo = createRoute({ getParentRoute: () => investorRoute, path: '/ipo', component: IpoPage })
const investorIpoApply = createRoute({ getParentRoute: () => investorRoute, path: '/ipo/$ipoId/apply', component: IpoApplyPage })
const investorPortfolio = createRoute({ getParentRoute: () => investorRoute, path: '/portfolio', component: PortfolioPage })
const investorOrders = createRoute({ getParentRoute: () => investorRoute, path: '/orders', component: OrdersPage })
const investorWallet = createRoute({ getParentRoute: () => investorRoute, path: '/wallet', component: WalletPage })
const investorLeaderboard = createRoute({ getParentRoute: () => investorRoute, path: '/leaderboard', component: LeaderboardPage })

// Officer
const officerRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/officer',
  component: () => <RequireRole role="Officer"><OfficerLayout /></RequireRole>,
})
const officerIndex = createRoute({ getParentRoute: () => officerRoute, path: '/', component: OfficerIpoPage })

// Company representative
const companyRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/company',
  component: () => <RequireRole role="Company"><CompanyLayout /></RequireRole>,
})
const companyIndex = createRoute({ getParentRoute: () => companyRoute, path: '/', component: CompanyIpoPage })

// Admin
const adminRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/admin',
  component: () => <RequireRole role="Admin"><AdminLayout /></RequireRole>,
})
const adminIndex = createRoute({ getParentRoute: () => adminRoute, path: '/', component: AdminOverviewPage })
const adminUsers = createRoute({ getParentRoute: () => adminRoute, path: '/users', component: AdminUsersPage })
const adminStocks = createRoute({ getParentRoute: () => adminRoute, path: '/stocks', component: AdminStocksPage })
const adminMarket = createRoute({ getParentRoute: () => adminRoute, path: '/market', component: AdminMarketPage })
const adminSettings = createRoute({ getParentRoute: () => adminRoute, path: '/settings', component: AdminSettingsPage })

const routeTree = rootRoute.addChildren([
  indexRoute,
  loginRoute,
  investorRoute.addChildren([
    investorIndex, investorMarket, investorIpo, investorIpoApply, investorPortfolio,
    investorOrders, investorWallet, investorLeaderboard,
  ]),
  officerRoute.addChildren([officerIndex]),
  companyRoute.addChildren([companyIndex]),
  adminRoute.addChildren([adminIndex, adminUsers, adminStocks, adminMarket, adminSettings]),
])

export const router = createRouter({ routeTree })

declare module '@tanstack/react-router' {
  interface Register {
    router: typeof router
  }
}
