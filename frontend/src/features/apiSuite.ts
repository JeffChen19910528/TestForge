import { formatPairs, parsePairs } from '../services/format'
import { categories, type TestCategory } from '../types'

export interface ApiTestForm {
  name: string
  category: TestCategory
  method: string
  url: string
  headers: string
  query: string
  body: string
  status: number | null
  assertions: string
  /** Fields the form does not edit (extract, schema, maxMs...) are preserved. */
  rest: Record<string, unknown>
}

export interface SuiteForm { baseUrl: string; tests: ApiTestForm[]; rest: Record<string, unknown> }

// eslint-disable-next-line @typescript-eslint/no-explicit-any
type Raw = Record<string, any>

export function toForm(json: string): SuiteForm {
  const { baseUrl = '', tests = [], ...rest } = JSON.parse(json) as Raw
  return {
    baseUrl,
    rest,
    tests: (tests as Raw[]).map(({ name = '', category, method = 'GET', url = '', headers = {}, query = {}, body, expect = {}, ...other }) => ({
      name, method, url,
      category: categories.find((c) => c.toLowerCase() === String(category).toLowerCase()) ?? 'Api',
      headers: formatPairs(headers),
      query: formatPairs(query),
      body: body === undefined ? '' : typeof body === 'string' ? body : JSON.stringify(body, null, 2),
      status: expect.status ?? null,
      assertions: expect.json?.length ? JSON.stringify(expect.json) : '',
      rest: { ...other, expect },
    })),
  }
}

export function fromForm(form: SuiteForm): string {
  return JSON.stringify({
    ...form.rest,
    baseUrl: form.baseUrl || undefined,
    tests: form.tests.map((t) => {
      const { expect = {}, ...other } = t.rest as Raw
      let body: unknown = t.body || undefined
      // JSON is stored as JSON; anything else is sent as the literal text.
      if (t.body.trim().startsWith('{') || t.body.trim().startsWith('[')) body = JSON.parse(t.body)
      return {
        ...other,
        name: t.name, category: t.category, method: t.method, url: t.url,
        headers: parsePairs(t.headers), query: parsePairs(t.query), body,
        expect: { ...expect, status: t.status ?? undefined, json: t.assertions.trim() ? JSON.parse(t.assertions) : [] },
      }
    }),
  }, null, 2)
}
