import { ClipboardCheck } from 'lucide-react'
import { AppShell, type ShellLink } from '../../shared/ui/AppShell'

// The exchange officer's frame. Its menu only shows officer work: IPOs and allotment.

const links: ShellLink[] = [
  { to: '/officer', label: 'IPO desk', icon: ClipboardCheck, exact: true },
]

export default function OfficerLayout() {
  return <AppShell subtitle="Exchange officer desk" links={links} />
}
