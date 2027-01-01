import { describe, expect, it } from 'vitest'
import { artifactLines, move, newDefinition, newJob, parseArtifacts, removeStage, renameStage, uniqueName } from './model'

const two = () => {
  const d = newDefinition()
  d.stages.push({ name: 'test', parallel: true, dependsOn: ['build'], jobs: [{ ...newJob('unit'), needs: ['build/build'] }] })
  return d
}

describe('pipeline model', () => {
  it('renames a stage together with its references', () => {
    const d = renameStage(two(), 0, 'compile')
    expect(d.stages[1]!.dependsOn).toEqual(['compile'])
    expect(d.stages[1]!.jobs[0]!.needs).toEqual(['compile/build'])
  })

  it('removes a stage without leaving dangling references', () => {
    const d = removeStage(two(), 0)
    expect(d.stages).toHaveLength(1)
    expect(d.stages[0]!.dependsOn).toEqual([])
    expect(d.stages[0]!.jobs[0]!.needs).toEqual([])
  })

  it('moves within bounds and picks unused names', () => {
    expect(move([1, 2, 3], 0, 1)).toEqual([2, 1, 3])
    expect(move([1, 2, 3], 0, -1)).toEqual([1, 2, 3])
    expect(uniqueName('job', ['job', 'job-2'])).toBe('job-3')
  })

  it('round-trips artifact lines', () => {
    const artifacts = [{ path: 'dist/*.whl', name: 'wheel', type: 'package' }, { path: 'out', name: null, type: 'build' }]
    expect(parseArtifacts(artifactLines(artifacts))).toEqual(artifacts)
  })
})
