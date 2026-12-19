import { ArrowLeftRight, Building2, LayoutDashboard, Settings, Users } from 'lucide-react'
import { AppShell, type ShellLink } from '../../shared/ui/AppShell'

// The admin's frame: all sections, only for the system admin.

const links: ShellLink[] = [
  { to: '/admin', label: 'Overview', icon: LayoutDashboard, exact: true },
  { to: '/admin/users', label: 'Users', icon: Users },
  { to: '/admin/stocks', label: 'Stocks', icon: Building2 },
  { to: '/admin/market', label: 'Orders and trades', icon: ArrowLeftRight },
  { to: '/admin/settings', label: 'Settings', icon: Settings },
]

export default function AdminLayout() {
  return <AppShell subtitle="System admin" links={links} />
}
