import {
  CandlestickChart, LayoutDashboard, PieChart, Rocket, ScrollText, Trophy, Wallet,
} from 'lucide-react'
import { AppShell, type ShellLink } from '../../shared/ui/AppShell'

// The investor's frame. Its menu is the investor's own pages only.

const links: ShellLink[] = [
  { to: '/investor', label: 'Dashboard', icon: LayoutDashboard, exact: true },
  { to: '/investor/market', label: 'Market', icon: CandlestickChart },
  { to: '/investor/ipo', label: 'IPO', icon: Rocket },
  { to: '/investor/portfolio', label: 'Portfolio', icon: PieChart },
  { to: '/investor/orders', label: 'Orders', icon: ScrollText },
  { to: '/investor/wallet', label: 'Wallet', icon: Wallet },
  { to: '/investor/leaderboard', label: 'Leaderboard', icon: Trophy },
]

export default function InvestorLayout() {
  return <AppShell subtitle="Investor desk" links={links} showWallet />
}
