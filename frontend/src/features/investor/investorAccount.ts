import { createContext, useContext } from 'react'
import type { User } from '../../shared/api/types'
import type { Snapshot } from './market/feed'

export type InvestorAccount = Snapshot<User> & { refresh: () => void }

export const InvestorAccountContext = createContext<InvestorAccount | null>(null)

/** The account feed owned by the shared investor bar (balance, stale state and refresh). */
export function useInvestorAccount() {
  const account = useContext(InvestorAccountContext)
  if (!account) throw new Error('useInvestorAccount must be used inside InvestorShell')
  return account
}
