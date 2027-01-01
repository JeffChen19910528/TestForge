export interface Artifact { path: string; name?: string | null; type: string }
export interface Job {
  name: string
  type: string
  needs: string[]
  if?: string | null
  env: Record<string, string>
  workingDirectory?: string | null
  timeoutSeconds?: number | null
  maxMemoryMb?: number | null
  retry: number
  continueOnError: boolean
  command?: string | null
  shell?: string | null
  category?: string | null
  categories: string[]
  mode?: string | null
  action?: string | null
  project?: string | null
  configuration?: string | null
  runtime?: string | null
  selfContained?: boolean | null
  args: string[]
  artifacts: Artifact[]
  target?: string | null
  artifact?: string | null
  gate?: { maxFailedTests?: number | null; minLineCoverage?: number | null; minBranchCoverage?: number | null; noNewFailures: boolean } | null
}
export interface Stage { name: string; dependsOn?: string[] | null; parallel: boolean; if?: string | null; jobs: Job[] }
export interface Definition {
  name: string
  version: number
  releaseVersion?: string | null
  parameters: { name: string; default: string; required: boolean; description?: string | null }[]
  env: Record<string, string>
  profile?: string | null
  workspace: string
  triggers: {
    manual: boolean
    commit?: { branches: string[] } | null
    branch?: { branches: string[] } | null
    push?: { branches: string[] } | null
    files?: { paths: string[]; debounceSeconds: number } | null
    schedule: { cron?: string | null; everyMinutes?: number | null }[]
    webhook: boolean
  }
  concurrency: { maxParallelJobs?: number | null }
  stages: Stage[]
}

export const jobTypes = ['command', 'test', 'dotnet', 'python', 'node', 'quality', 'deploy', 'artifact']
export const actions: Record<string, string[]> = {
  dotnet: ['restore', 'build', 'publish', 'pack'],
  python: ['install', 'wheel'],
  node: ['install', 'build', 'test', 'pack', 'run'],
}

export const newJob = (name: string): Job => ({ name, type: 'command', command: 'echo hello', needs: [], env: {}, retry: 0, continueOnError: false, categories: [], args: [], artifacts: [] })

export const newDefinition = (): Definition => ({
  name: 'New pipeline',
  version: 1,
  parameters: [],
  env: {},
  workspace: 'copy',
  triggers: { manual: true, schedule: [], webhook: false },
  concurrency: {},
  stages: [{ name: 'build', parallel: false, jobs: [newJob('build')] }],
})

/** A name not used by any of `taken`: base, base-2, base-3, ... */
export function uniqueName(base: string, taken: string[]) {
  let name = base
  for (let i = 2; taken.includes(name); i++) name = `${base}-${i}`
  return name
}

export function move<T>(items: T[], index: number, by: -1 | 1): T[] {
  const to = index + by
  if (to < 0 || to >= items.length) return items
  const copy = [...items]
  ;[copy[index], copy[to]] = [copy[to]!, copy[index]!]
  return copy
}

/** Renames a stage and updates everything that referred to it. */
export function renameStage(definition: Definition, index: number, name: string): Definition {
  const old = definition.stages[index]!.name
  return {
    ...definition,
    stages: definition.stages.map((stage, i) => ({
      ...stage,
      name: i === index ? name : stage.name,
      dependsOn: stage.dependsOn?.map((d) => (d === old ? name : d)),
      jobs: stage.jobs.map((job) => ({ ...job, needs: job.needs.map((n) => (n.startsWith(`${old}/`) ? `${name}/${n.slice(old.length + 1)}` : n)) })),
    })),
  }
}

/** Removes a stage, dropping references to it so that the definition stays valid. */
export function removeStage(definition: Definition, index: number): Definition {
  const old = definition.stages[index]!.name
  return {
    ...definition,
    stages: definition.stages.filter((_, i) => i !== index).map((stage) => ({
      ...stage,
      dependsOn: stage.dependsOn?.filter((d) => d !== old),
      jobs: stage.jobs.map((job) => ({ ...job, needs: job.needs.filter((n) => !n.startsWith(`${old}/`)) })),
    })),
  }
}

export const lines = (text: string) => text.split('\n').map((l) => l.trim()).filter(Boolean)
export const artifactLines = (artifacts: Artifact[]) => artifacts.map((a) => [a.path, a.name ?? '', a.type].join(' | ')).join('\n')
export const parseArtifacts = (text: string): Artifact[] =>
  lines(text).map((line) => {
    const [path = '', name = '', type = ''] = line.split('|').map((p) => p.trim())
    return { path, name: name || null, type: type || 'build' }
  })

export interface PipelineRun {
  id: string; pipelineId: string; projectId: string; number: number; state: string; trigger: string; branch?: string; commit?: string
  version: string; queuedAt: string; startedAt?: string; endedAt?: string; durationMs: number; error?: string; pinned: boolean
}
export interface JobRun { id: string; stage: string; name: string; type: string; state: string; attempts: number; durationMs: number; error?: string; testExecutionId?: string; startedAt?: string }
export interface BuildArtifact { id: string; projectId: string; executionId: string; name: string; type: string; version: string; platform: string; size: number; sha256: string; createdAt: string; relativePath: string }
export const finished = (state: string) => !['Queued', 'Starting', 'Running'].includes(state)
