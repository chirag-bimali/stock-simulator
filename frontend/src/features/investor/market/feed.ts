export type Snapshot<T> = { data: T | null; stale: boolean; error: string }
export function empty<T>(): Snapshot<T> { return { data: null, stale: false, error: '' } }

/** Keep one request in flight. A write invalidates any read that started before it. */
export function createFeed<T>(load: () => Promise<T>, publish: (state: Snapshot<T>) => void) {
  let state = empty<T>(), active = true, busy = false, invalidated = false
  function update(next: Snapshot<T>) { state = next; publish(next) }
  async function poll() {
    if (!active || busy) return
    busy = true
    try {
      const data = await load()
      if (active && !invalidated) update({ data, stale: false, error: '' })
    } catch (e) {
      if (active && !invalidated) update({ ...state, stale: true, error: e instanceof Error ? e.message : 'Refresh failed.' })
    } finally {
      busy = false
      if (invalidated) { invalidated = false; void poll() }
    }
  }
  return { poll, stop() { active = false }, refresh() {
    if (!active) return
    update({ ...state, stale: true })
    if (busy) invalidated = true
    else void poll()
  } }
}
