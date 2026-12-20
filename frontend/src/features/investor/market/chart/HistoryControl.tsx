import { useEffect, useId, useRef, useState } from 'react'
import { beforeEndOfDay, nptDay, type HistoryPage } from './history'

interface Props {
  enabled: boolean; toggle: () => void; page: HistoryPage | null; jump: (before: string) => void
}
export function HistoryControl({ enabled, toggle, page, jump }: Props) {
  const [open, setOpen] = useState(false)
  const wrapper = useRef<HTMLDivElement>(null), trigger = useRef<HTMLButtonElement>(null)
  const id = useId()
  useEffect(() => {
    if (!open) return
    function dismiss(event: Event) { if (!wrapper.current?.contains(event.target as Node)) setOpen(false) }
    document.addEventListener('pointerdown', dismiss); document.addEventListener('focusin', dismiss)
    return () => { document.removeEventListener('pointerdown', dismiss); document.removeEventListener('focusin', dismiss) }
  }, [open])
  function close() { setOpen(false); trigger.current?.focus() }
  return <div ref={wrapper} className="mc-history-control" onKeyDown={e => {
    if (open && e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); close() }
  }}>
    <button ref={trigger} type="button" aria-expanded={open} aria-controls={open ? id : undefined} onClick={() => setOpen(!open)}>History</button>
    {open && <div className="mc-history-menu" id={id} role="group" aria-label="History settings">
      <label className="mc-switch"><input type="checkbox" role="switch" checked={enabled} onChange={toggle}/> Show synthetic history</label>
      <form onSubmit={e => {
        e.preventDefault(); const input = e.currentTarget.elements.namedItem('day') as HTMLInputElement
        if (page && input.value && input.validity.valid) { jump(beforeEndOfDay(input.value, page.endUtc)); close() }
      }}>
        <label>Jump to date (NPT)<input type="date" name="day" required disabled={!page}
          min={page && nptDay(Date.parse(page.startUtc)) || undefined} max={page && nptDay(Date.parse(page.endUtc)-1) || undefined}/></label>
        <button type="submit" disabled={!page}>Go</button>
      </form>
    </div>}
  </div>
}
