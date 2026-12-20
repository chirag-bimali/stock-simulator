// The investor's own pages. Order matches the approved navigation bar.
export interface InvestorLink {
  to: string
  label: string
  exact?: boolean
}

export const investorLinks: InvestorLink[] = [
  { to: '/investor', label: 'Dashboard', exact: true },
  { to: '/investor/market', label: 'Market' },
  { to: '/investor/ipo', label: 'IPO' },
  { to: '/investor/portfolio', label: 'Portfolio' },
  { to: '/investor/orders', label: 'Orders' },
  { to: '/investor/wallet', label: 'Wallet' },
  { to: '/investor/leaderboard', label: 'Leaderboard' },
]

/** Dashboard is exact; every other page also owns its nested routes (for example /ipo/$id/apply). */
export function isInvestorLinkActive(pathname: string, link: InvestorLink) {
  if (link.exact) return pathname === link.to
  return pathname === link.to || pathname.startsWith(`${link.to}/`)
}

export function currentInvestorLink(pathname: string) {
  return investorLinks.find((link) => isInvestorLinkActive(pathname, link)) ?? investorLinks[0]
}
