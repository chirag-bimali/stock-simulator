// Investor IPO index: three category tabs, ten offerings per page. Tabs keep the
// current spot in the list; pages stay inside the list when a poll shrinks it.

export type IpoTab = 'current' | 'upcoming' | 'results'

export const IPO_PAGE_SIZE = 10

export interface IpoPage<T> {
  items: T[]
  page: number
  pageCount: number
  hasPrevious: boolean
  hasNext: boolean
  rangeLabel: string
  pageLabel: string
}

function clampIpoPage(page: number, total: number, pageSize = IPO_PAGE_SIZE): number {
  const pageCount = Math.ceil(total / pageSize)
  return Math.min(Math.max(0, Math.trunc(page)), Math.max(0, pageCount - 1))
}

export function ipoPage<T>(list: readonly T[], page: number, pageSize = IPO_PAGE_SIZE): IpoPage<T> {
  const pageCount = Math.ceil(list.length / pageSize)
  const safePage = clampIpoPage(page, list.length, pageSize)
  const start = safePage * pageSize
  const items = list.slice(start, start + pageSize)
  return {
    items,
    page: safePage,
    pageCount,
    hasPrevious: safePage > 0,
    hasNext: start + pageSize < list.length,
    rangeLabel: list.length === 0 ? '0 IPOs' : `${start + 1}–${start + items.length} of ${list.length} IPOs`,
    pageLabel: `Page ${safePage + 1} of ${Math.max(1, pageCount)}`,
  }
}

export interface IpoIndexState {
  tab: IpoTab
  page: number
}

export type IpoIndexAction =
  | { type: 'tab'; tab: IpoTab }
  | { type: 'page'; page: number; total: number }
  | { type: 'clamp'; total: number }

export function ipoIndexReducer(state: IpoIndexState, action: IpoIndexAction): IpoIndexState {
  if (action.type === 'tab') return { tab: action.tab, page: 0 }
  if (action.type === 'page') {
    const page = clampIpoPage(action.page, action.total)
    return page === state.page ? state : { ...state, page }
  }
  const page = clampIpoPage(state.page, action.total)
  return page === state.page ? state : { ...state, page }
}
