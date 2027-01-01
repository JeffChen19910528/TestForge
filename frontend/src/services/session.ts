// The browser holds a signed session token, never the account's API token.
const key = 'testforge.session'
export const signedOut = 'testforge:signed-out'

export const session = {
  get: () => localStorage.getItem(key),
  clear() {
    localStorage.removeItem(key)
    window.dispatchEvent(new Event(signedOut))
  },
  /** Exchanges a one-time code or an API token; resolves to false when it is not accepted. */
  async signIn(code: string) {
    const response = await fetch('/api/auth/session', {
      method: 'POST',
      headers: { 'X-TestForge': '1', 'Content-Type': 'application/json' },
      body: JSON.stringify({ code }),
    })
    if (!response.ok) return false
    localStorage.setItem(key, ((await response.json()) as { token: string }).token)
    return true
  },
  /** Uses the code `testforge open` put after the # of the address, and removes it from the address bar. */
  async consumeCode() {
    const match = /^#code=(.+)$/.exec(window.location.hash)
    if (!match) return
    history.replaceState(null, '', window.location.pathname + window.location.search)
    await this.signIn(decodeURIComponent(match[1]!))
  },
}

export const authHeaders = (): Record<string, string> => {
  const token = session.get()
  return token ? { 'X-TestForge': '1', Authorization: `Bearer ${token}` } : { 'X-TestForge': '1' }
}

/** Downloads need the header too, so they cannot be plain links. */
export async function download(path: string, fallbackName: string) {
  const response = await fetch(`/api${path}`, { headers: authHeaders() })
  if (!response.ok) throw new Error(`Download failed (${response.status})`)
  const name = /filename="?([^";]+)/.exec(response.headers.get('Content-Disposition') ?? '')?.[1] ?? fallbackName
  const url = URL.createObjectURL(await response.blob())
  const link = Object.assign(document.createElement('a'), { href: url, download: name })
  link.click()
  setTimeout(() => URL.revokeObjectURL(url), 10_000)
}
