import { afterEach, describe, expect, it, vi } from 'vitest'
import { api, ApiError } from './api'

afterEach(() => vi.unstubAllGlobals())

describe('api client', () => {
  it('sends the anti-CSRF header and JSON body', async () => {
    const fetch = vi.fn().mockResolvedValue(new Response('{"ok":true}'))
    vi.stubGlobal('fetch', fetch)
    await api.post('/x', { a: 1 })
    expect(fetch).toHaveBeenCalledWith('/api/x', expect.objectContaining({
      method: 'POST', body: '{"a":1}', headers: { 'X-TestForge': '1', 'Content-Type': 'application/json' },
    }))
  })

  it('surfaces the server error message', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(new Response('{"error":"Not trusted"}', { status: 400 })))
    await expect(api.post('/x')).rejects.toEqual(new ApiError('Not trusted', 400))
  })
})
