import { useLayoutEffect, useRef, type ReactNode } from 'react'

interface AccessibleDialogProps {
  title: string
  close: () => void
  children: ReactNode
  focusKey?: string
}

export function AccessibleDialog({ title, close, children, focusKey }: AccessibleDialogProps) {
  const ref = useRef<HTMLDialogElement>(null)

  useLayoutEffect(() => {
    const dialog = ref.current
    if (!dialog) return
    const opener = document.activeElement instanceof HTMLElement ? document.activeElement : null
    if (!dialog.open) dialog.showModal()
    return () => {
      if (dialog.open) dialog.close()
      if (opener?.isConnected) opener.focus()
    }
  }, [])

  useLayoutEffect(() => {
    const dialog = ref.current
    const focusTarget = dialog?.querySelector<HTMLElement>('[data-dialog-focus]') ?? dialog?.querySelector<HTMLElement>('button')
    focusTarget?.focus()
  }, [focusKey, title])

  return (
    <dialog
      ref={ref}
      className="task-dialog"
      aria-labelledby="task-dialog-title"
      onCancel={event => { event.preventDefault(); close() }}
      onClick={event => { if (event.target === event.currentTarget) close() }}
    >
      <header className="task-dialog-head">
        <h2 id="task-dialog-title">{title}</h2>
        <button type="button" aria-label={`Close ${title}`} onClick={close}>×</button>
      </header>
      <div className="task-dialog-body">{children}</div>
    </dialog>
  )
}
