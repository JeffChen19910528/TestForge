import { describe, expect, it } from 'vitest'
import type { TestCase } from '../types'
import { buildTree, filterTests } from './tree'

const test = (id: string, suite: string, over: Partial<TestCase> = {}): TestCase => ({
  id, key: `${suite}.${id}`, name: id, suite, framework: 'xunit', target: 'a.csproj', category: 'Unit', categoryReason: 'framework default',
  critical: false, sourceFile: null, sourceLine: null, lastStatus: 'Passed', lastDurationMs: 1, lastRunAt: null, ...over,
})

describe('test explorer', () => {
  const tests = [test('adds', 'Math'), test('reads', 'Io', { category: 'Integration', lastStatus: 'Failed' })]

  it('filters by text, category and status together', () => {
    expect(filterTests(tests, 'ADD')).toHaveLength(1)
    expect(filterTests(tests, '', 'Integration', 'Failed').map((t) => t.id)).toEqual(['reads'])
    expect(filterTests(tests, 'adds', 'Integration')).toHaveLength(0)
  })

  it('groups by framework target, then suite', () => {
    const [root] = buildTree(tests)
    expect(root.title).toBe('xunit (a.csproj)')
    expect(root.children!.map((c) => c.title)).toEqual(['Math (1)', 'Io (1)'])
    expect(root.children![0].children![0].key).toBe('adds')
  })
})
