import type { ReactNode } from 'react'
import type { LucideIcon } from 'lucide-react'

// Small reusable building blocks that every screen shares.

export function Card({
  title, icon: Icon, action, children, className = '',
}: {
  title?: string
  icon?: LucideIcon
  action?: ReactNode
  children: ReactNode
  className?: string
}) {
  return (
    <section className={`card ${className}`}>
      {(title || action) && (
        <header className="flex flex-wrap items-center justify-between gap-2 border-b border-gray-100 px-4 py-3">
          {title && (
            <h2 className="flex items-center gap-2 text-sm font-semibold text-gray-800">
              {Icon && <Icon size={16} className="text-indigo-600" />}
              {title}
            </h2>
          )}
          {action}
        </header>
      )}
      {/* Tables can be wider than a phone screen, so the card scrolls sideways instead of squashing them. */}
      <div className="overflow-x-auto p-3 sm:p-4">{children}</div>
    </section>
  )
}

/** Summary tiles across dashboards; callers can opt into a three-column portfolio or feature first value. */
export function StatRow({ items, columns = 4, featuredFirst = false }: {
  items: { label: string; value: string; hint?: string; icon?: LucideIcon }[]
  columns?: 3 | 4
  featuredFirst?: boolean
}) {
  const columnsClass = featuredFirst ? 'xl:grid-cols-5' : columns === 3 ? 'xl:grid-cols-3' : 'xl:grid-cols-4'
  return (
    <div className={`grid grid-cols-2 gap-3 sm:gap-4 ${columnsClass}`}>
      {items.map((item, index) => {
        const Icon = item.icon
        const featured = featuredFirst && index === 0
        return (
          <div key={item.label} className={`card flex items-start gap-3 p-3 sm:p-4 ${featured ? 'col-span-2 xl:col-span-2 border-[#b1e6cf] bg-[#edf6f1]' : ''}`}>
            {Icon && (
              <span className="hidden h-9 w-9 shrink-0 items-center justify-center rounded-lg bg-indigo-50 text-indigo-600 sm:flex">
                <Icon size={18} />
              </span>
            )}
            <div className="min-w-0">
              <p className="text-[10px] font-semibold uppercase tracking-wide text-gray-500 sm:text-xs">{item.label}</p>
              <p className={featured ? 'mt-1 truncate text-xl font-bold text-[#103e45] sm:text-2xl' : 'mt-1 truncate text-base font-semibold text-gray-900 sm:text-xl'}>{item.value}</p>
              {item.hint && <p className="mt-0.5 text-[11px] text-gray-500 sm:text-xs">{item.hint}</p>}
            </div>
          </div>
        )
      })}
    </div>
  )
}

export function ErrorNote({ message }: { message: string }) {
  if (!message) return null
  return <p className="rounded-lg bg-red-50 px-3 py-2 text-sm text-red-700">{message}</p>
}

export function InfoNote({ message }: { message: string }) {
  if (!message) return null
  return <p className="rounded-lg bg-emerald-50 px-3 py-2 text-sm text-emerald-800">{message}</p>
}

export function Empty({ text }: { text: string }) {
  return <p className="py-6 text-center text-sm text-gray-400">{text}</p>
}

export function Loading() {
  return <p className="py-6 text-center text-sm text-gray-400">Loading...</p>
}

/** A little coloured pill for order and IPO statuses. */
export function Badge({ text }: { text: string }) {
  const tone =
    text === 'Open' || text === 'Applied' ? 'bg-blue-50 text-blue-700' :
    text === 'Submitted' ? 'bg-amber-50 text-amber-700' :
    text === 'Upcoming' ? 'bg-violet-50 text-violet-700' :
    text === 'Rejected' ? 'bg-red-50 text-red-700' :
    text === 'Filled' || text === 'Allotted' || text === 'Completed' ? 'bg-emerald-50 text-emerald-700' :
    text === 'Cancelled' || text === 'NotAllotted' || text === 'Closed' ? 'bg-gray-100 text-gray-600' :
    text === 'PartiallyFilled' ? 'bg-amber-50 text-amber-700' :
    text === 'Admin' ? 'bg-indigo-50 text-indigo-700' :
    text === 'Officer' ? 'bg-amber-50 text-amber-700' :
    text === 'Company' ? 'bg-violet-50 text-violet-700' :
    'bg-gray-100 text-gray-600'
  return <span className={`inline-block whitespace-nowrap rounded px-2 py-0.5 text-xs font-medium ${tone}`}>{text}</span>
}
