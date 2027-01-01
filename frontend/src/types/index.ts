export type TestStatus = 'NotRun' | 'Passed' | 'Failed' | 'Skipped' | 'TimedOut' | 'Cancelled' | 'InfrastructureError'
export type TestCategory = 'Unit' | 'Component' | 'Service' | 'Integration' | 'Api' | 'E2E'
export type RunState = 'Queued' | 'Running' | 'Completed' | 'Cancelled' | 'Faulted'
export type RunMode = 'All' | 'Category' | 'Failed' | 'Selected' | 'Regression'
export type GateStatus = 'NotEvaluated' | 'Passed' | 'Warning' | 'Failed'

export const categories: TestCategory[] = ['Unit', 'Component', 'Service', 'Api', 'Integration', 'E2E']

export interface QualityGatePolicy {
  maxFailedTests: number | null
  noNewFailures: boolean
  noNewSkipped: boolean
  noCriticalFailures: boolean
  minLineCoverage: number | null
  minBranchCoverage: number | null
  maxDurationSeconds: number | null
}

export interface ProjectSettings {
  timeoutSeconds: number
  maxMemoryMb: number | null
  retryCount: number
  maxParallelTargets: number
  collectCoverage: boolean
  pythonPath: string | null
  environmentProfileId: string | null
  disabledFrameworks: string[]
  categoryOrder: TestCategory[]
  environment: Record<string, string>
  qualityGate: QualityGatePolicy
}

export interface Project {
  id: string
  name: string
  rootPath: string
  trusted: boolean
  lastScannedAt: string | null
  settings: ProjectSettings
  scan: {
    languages: string[]
    targets: { framework: string; path: string; command: string }[]
    projectFiles: string[]
    dependencies: string[]
    entryPoints: string[]
    apiSpecifications: string[]
    coverageConfigurations: string[]
    missingDependencies: string[]
    warnings: string[]
  }
}

export interface TestCase {
  id: string
  key: string
  name: string
  suite: string
  framework: string
  target: string
  category: TestCategory
  categoryReason: string
  critical: boolean
  sourceFile: string | null
  sourceLine: number | null
  lastStatus: TestStatus
  lastDurationMs: number | null
  lastRunAt: string | null
}

export interface Execution {
  id: string
  projectId: string
  mode: RunMode
  state: RunState
  queuedAt: string
  startedAt: string | null
  total: number
  passed: number
  failed: number
  skipped: number
  timedOut: number
  cancelled: number
  errors: number
  notRun: number
  flaky: number
  lineCoverage: number | null
  branchCoverage: number | null
  pinned: boolean
  gateStatus: GateStatus
  gateRules: { rule: string; status: GateStatus; detail: string }[]
  warnings: string[]
  environment: Record<string, string>
  durationMs: number
}

export interface ExecutionItem {
  id: string
  testId: string | null
  key: string
  name: string
  suite: string
  framework: string
  target: string
  category: TestCategory
  status: TestStatus
  startedAt: string
  durationMs: number
  errorMessage: string | null
  exceptionType: string | null
  stackTrace: string | null
  stdOut: string | null
  stdErr: string | null
  sourceFile: string | null
  sourceLine: number | null
  retryCount: number
  flaky: boolean
  attempts: { number: number; status: TestStatus; durationMs: number; errorMessage: string | null }[]
}

export interface CoverageFile {
  id: string
  file: string
  module: string
  framework: string
  linesCovered: number
  linesTotal: number
  branchesCovered: number
  branchesTotal: number
  methodsCovered: number
  methodsTotal: number
  classes?: { name: string; linesCovered: number; linesTotal: number }[] | null
  uncoveredLines: number[]
}

export interface ItemRef { framework: string; target: string; key: string; detail: string }

export interface Regression {
  baselineId: string | null
  comparable: boolean
  limitations: string[]
  newFailures: ItemRef[]
  fixed: ItemRef[]
  newSkipped: ItemRef[]
  newInfrastructureErrors: ItemRef[]
  slower: ItemRef[]
  lineCoverageDelta: number | null
  branchCoverageDelta: number | null
}

export interface ExecutionDetail {
  execution: Execution
  project: { id: string; name: string }
  items: ExecutionItem[]
  coverage: CoverageFile[]
  regression: Regression
  artifacts: { id: string; name: string; relativePath: string; size: number }[]
}

export interface Profile {
  id: string
  name: string
  isProduction: boolean
  allowedHosts: string[]
  variables: Record<string, string>
  secrets: Record<string, string>
}

export interface Definition { id: string; name: string; definition: string }

export interface CleanupPlan {
  items: { kind: string; path: string; bytes: number; reason: string }[]
  executions: number
  files: number
  bytes: number
  protected: string[]
}

export interface CleanupRun {
  id: string
  at: string
  trigger: string
  executions: number
  files: number
  bytes: number
  details: string[]
}
