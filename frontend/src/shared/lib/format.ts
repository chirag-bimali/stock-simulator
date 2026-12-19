// Small helpers used all over the screens.

/** Turns 12345.5 into "Rs. 12,345.50" (currency symbol comes from the settings). */
export function money(value: number, symbol = 'Rs.'): string {
  return `${symbol} ${value.toLocaleString('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 2 })}`
}

/** Plain number with two decimals. */
export function num(value: number): string {
  return value.toLocaleString('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 2 })
}

/** Short date and time, for example "18 Dec, 4:30 pm". */
export function when(iso: string | null): string {
  if (!iso) return '-'
  const date = new Date(iso)
  if (Number.isNaN(date.getTime())) return '-'
  return date.toLocaleString('en-GB', { day: '2-digit', month: 'short', hour: '2-digit', minute: '2-digit' })
}

/** Just the day, for example "20 Dec 2026" (used for opening dates). */
export function day(iso: string | null): string {
  if (!iso) return '-'
  const date = new Date(iso)
  if (Number.isNaN(date.getTime())) return '-'
  return date.toLocaleDateString('en-GB', { day: '2-digit', month: 'short', year: 'numeric' })
}

/** Turns a date into the "yyyy-mm-dd" value an <input type="date"> expects. */
export function dateInput(iso: string | null): string {
  if (!iso) return ''
  return iso.slice(0, 10)
}

/** Green for gains, red for losses. */
export function changeClass(value: number): string {
  if (value > 0) return 'up'
  if (value < 0) return 'down'
  return 'text-gray-500'
}

export function signed(value: number): string {
  return `${value > 0 ? '+' : ''}${num(value)}`
}
