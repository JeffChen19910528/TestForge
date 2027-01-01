import { execFileSync, spawn, type ChildProcess } from 'node:child_process'
import { existsSync, mkdtempSync, rmSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join, resolve } from 'node:path'

export const repo = resolve(import.meta.dirname, '../..')
export const example = (name: string) => join(repo, 'examples', name)
export const screenshot = (name: string) => join(repo, 'docs', 'screenshots', `${name}.png`)

const executable = process.env.TESTFORGE_EXE ?? join(repo, 'artifacts', 'publish', 'win-x64', process.platform === 'win32' ? 'testforge.exe' : 'testforge')

/** A real TestForge server (the published build) with a throwaway data directory. */
export class TestForge {
  readonly home = mkdtempSync(join(tmpdir(), 'tf-e2e-'))
  private child?: ChildProcess
  readonly url: string

  constructor(private port: number) {
    this.url = `http://localhost:${port}`
  }

  async start() {
    if (!existsSync(executable)) throw new Error(`${executable} not found. Run scripts/build.ps1 first.`)
    this.child = spawn(executable, ['serve', '--port', String(this.port)], { env: { ...process.env, TESTFORGE_HOME: this.home }, stdio: 'ignore' })
    for (let i = 0; i < 200; i++) {
      try {
        if ((await fetch(`${this.url}/api/health`)).ok) return
      } catch {
        await new Promise((r) => setTimeout(r, 100))
      }
    }
    throw new Error('TestForge did not start')
  }

  /** The API token of this instance, obtained the way a user would. */
  token() {
    return execFileSync(executable, ['token'], { env: { ...process.env, TESTFORGE_HOME: this.home }, encoding: 'utf8' }).trim()
  }

  /** Opens the dashboard signed in. The session is kept by the browser context for later visits. */
  async signIn(page: { goto(url: string): Promise<unknown>; getByRole(role: 'navigation' | 'menu'): { first(): { waitFor(): Promise<void> } } }) {
    await page.goto(`${this.url}/#code=${encodeURIComponent(this.token())}`)
    await page.getByRole('menu').first().waitFor()
  }

  async stop() {
    const child = this.child
    if (!child || child.exitCode !== null) return
    await new Promise((done) => { child.once('exit', done); child.kill() })
  }

  async dispose() {
    await this.stop()
    rmSync(this.home, { recursive: true, force: true, maxRetries: 5, retryDelay: 200 })
  }
}
