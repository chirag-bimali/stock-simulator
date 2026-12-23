export type WalletHistoryView = 'loading' | 'empty' | 'attempts-unavailable' | 'rows' | 'rows-unavailable'

export function walletHistoryView(
  hasRows: boolean,
  attemptsLoaded: boolean,
  loading: boolean,
  error: string,
): WalletHistoryView {
  if (error) return hasRows ? 'rows-unavailable' : 'attempts-unavailable'
  if (hasRows) return 'rows'
  if (!attemptsLoaded || loading) return 'loading'
  return 'empty'
}
