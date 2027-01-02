import type { TestCase } from '../types'

export function filterTests(tests: TestCase[], search: string, category?: string, status?: string) {
  const needle = search.trim().toLowerCase()
  return tests.filter((t) =>
    (!category || t.category === category) &&
    (!status || t.lastStatus === status) &&
    (!needle || `${t.name} ${t.suite} ${t.key}`.toLowerCase().includes(needle)))
}

export interface Node { key: string; title: string; children?: Node[] }

/** Framework and target, then suite, then test. */
export function buildTree(tests: TestCase[]): Node[] {
  const roots = new Map<string, Map<string, TestCase[]>>()
  for (const test of tests) {
    const root = `${test.framework} (${test.target})`
    const suites = roots.get(root) ?? new Map<string, TestCase[]>()
    roots.set(root, suites)
    const list = suites.get(test.suite)
    if (list) list.push(test)
    else suites.set(test.suite, [test])
  }
  return [...roots].map(([root, suites]) => ({
    key: `group:${root}`,
    title: root,
    children: [...suites].map(([suite, list]) => ({
      key: `group:${root}/${suite}`,
      title: `${suite || '(no suite)'} (${list.length})`,
      children: list.map((t) => ({ key: t.id, title: `${t.name} [${t.lastStatus}]` })),
    })),
  }))
}
