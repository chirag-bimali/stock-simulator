import { Building2 } from 'lucide-react'
import { AppShell, type ShellLink } from '../../shared/ui/AppShell'

// The company representative's frame. Its menu only has the company's own IPO applications.

const links: ShellLink[] = [
  { to: '/company', label: 'My IPO applications', icon: Building2, exact: true },
]

export default function CompanyLayout() {
  return <AppShell subtitle="Company desk" links={links} />
}
