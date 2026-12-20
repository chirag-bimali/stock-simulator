import { useLayoutEffect, useRef, type ReactNode } from 'react'

export function Dialog({title, close, children, sheet = false}: {title: string; close: () => void; children: ReactNode; sheet?: boolean}) {
  const ref = useRef<HTMLDialogElement>(null)
  useLayoutEffect(() => {
    const dialog = ref.current!
    const opener = document.activeElement instanceof HTMLElement ? document.activeElement : null
    dialog.showModal()
    return () => { dialog.close(); if (opener?.isConnected) opener.focus() }
  }, [])
  useLayoutEffect(() => {
    const dialog = ref.current
    const first = dialog?.querySelector<HTMLElement>('[data-mt-focus]') ?? dialog?.querySelector('button')
    first?.focus()
  }, [title])
  return <dialog ref={ref} className={`mt-dialog ${sheet ? 'mt-sheet' : ''}`} aria-label={title} onCancel={e => {e.preventDefault(); close()}}>
    <header className="mt-heading"><h2>{title}</h2><button aria-label={`Close ${title}`} onClick={close}>×</button></header>
    {children}
  </dialog>
}
