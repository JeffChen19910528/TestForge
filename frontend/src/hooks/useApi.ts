import { useCallback, useEffect, useState } from 'react'
import { api } from '../services/api'

/** Loads a GET resource; `poll` re-fetches every so many milliseconds while it returns a number. */
export function useApi<T>(path: string | null, poll?: (data: T) => number | null) {
  const [data, setData] = useState<T>()
  const [error, setError] = useState<string>()
  const [version, setVersion] = useState(0)
  const reload = useCallback(() => setVersion((v) => v + 1), [])

  useEffect(() => {
    setData(undefined)
    setError(undefined)
  }, [path])

  useEffect(() => {
    if (!path) return
    let cancelled = false
    let timer: number | undefined
    const load = async () => {
      try {
        const result = await api.get<T>(path)
        if (cancelled) return
        setData(result)
        setError(undefined)
        const next = poll?.(result)
        if (next) timer = window.setTimeout(load, next)
      } catch (e) {
        if (!cancelled) setError((e as Error).message)
      }
    }
    void load()
    return () => {
      cancelled = true
      window.clearTimeout(timer)
    }
    // `poll` is intentionally not a dependency: it is a new function on every render.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [path, version])

  return { data, error, reload, loading: path !== null && data === undefined && !error }
}
