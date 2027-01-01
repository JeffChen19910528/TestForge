import { Button, Drawer, Form, Input, InputNumber, Select, Space, Switch } from 'antd'
import { useState } from 'react'
import { formatPairs, parsePairs } from '../../services/format'
import { actions, artifactLines, jobTypes, lines, parseArtifacts, type Job } from './model'
import { t } from '../../i18n'

const categories = ['Unit', 'Component', 'Service', 'Api', 'Integration', 'E2E'].map((c) => ({ value: c.toLowerCase(), label: c }))
const options = (values: string[]) => values.map((v) => ({ value: v, label: v }))

export function JobDrawer({ job, needs, onClose, onSave }: { job: Job; needs: string[]; onClose: () => void; onSave: (job: Job) => void }) {
  const [form] = Form.useForm()
  const type = (Form.useWatch('type', form) as string | undefined) ?? job.type
  const [error, setError] = useState<string>()

  const save = async () => {
    const v = await form.validateFields()
    try {
      const gate = type === 'quality'
        ? { maxFailedTests: v.maxFailedTests ?? null, minLineCoverage: v.minLineCoverage ?? null, minBranchCoverage: v.minBranchCoverage ?? null, noNewFailures: !!v.noNewFailures }
        : null
      onSave({
        ...job,
        name: v.name, type, needs: v.needs ?? [], if: v.if || null, env: parsePairs(v.env ?? ''),
        workingDirectory: v.workingDirectory || null, timeoutSeconds: v.timeoutSeconds || null, retry: v.retry ?? 0, continueOnError: !!v.continueOnError,
        command: type === 'command' ? v.command : null,
        shell: type === 'command' && v.shell !== 'auto' ? v.shell : null,
        category: null,
        categories: type === 'test' ? v.categories ?? [] : [],
        mode: type === 'test' && v.mode !== 'all' ? v.mode : null,
        action: actions[type] ? v.action : null,
        project: type === 'dotnet' ? v.project || null : null,
        configuration: type === 'dotnet' ? v.configuration || null : null,
        runtime: type === 'dotnet' ? v.runtime || null : null,
        args: actions[type] ? lines(v.args ?? '') : [],
        artifacts: parseArtifacts(v.artifacts ?? ''),
        target: type === 'deploy' ? v.target : null,
        artifact: type === 'deploy' ? v.artifact : null,
        gate,
      })
    } catch (e) {
      setError((e as Error).message)
    }
  }

  return (
    <Drawer open size="large" title={t('Job {name}', { name: job.name })} onClose={onClose} extra={<Space><Button onClick={onClose}>{t('Cancel')}</Button><Button type="primary" onClick={() => void save()}>{t('Apply')}</Button></Space>}>
      <Form
        form={form}
        layout="vertical"
        initialValues={{
          ...job,
          env: formatPairs(job.env),
          shell: job.shell ?? 'auto',
          mode: job.mode ?? 'all',
          categories: [...job.categories, ...(job.category ? [job.category] : [])].map((c) => c.toLowerCase()),
          args: job.args.join('\n'),
          artifacts: artifactLines(job.artifacts),
          ...(job.gate ?? { maxFailedTests: 0, noNewFailures: false }),
        }}
      >
        <Form.Item name="name" label={t('Job name')} rules={[{ required: true }]}><Input /></Form.Item>
        <Form.Item name="type" label={t('Type')}><Select options={options(jobTypes)} /></Form.Item>
        {type === 'command' && (
          <>
            <Form.Item name="command" label={t('Script')} rules={[{ required: true }]} extra={t('Runs in a copy of the project with your user account. This is not a sandbox.')}>
              <Input.TextArea rows={5} style={{ fontFamily: 'monospace' }} />
            </Form.Item>
            <Form.Item name="shell" label={t('Shell')}><Select options={options(['auto', 'powershell', 'pwsh', 'bash'])} /></Form.Item>
          </>
        )}
        {type === 'test' && (
          <>
            <Form.Item name="categories" label={t('Categories (empty runs everything)')}><Select mode="multiple" options={categories} /></Form.Item>
            <Form.Item name="mode" label={t('Mode')}><Select options={options(['all', 'failed', 'regression'])} /></Form.Item>
          </>
        )}
        {actions[type] && (
          <>
            <Form.Item name="action" label={t('Action')} rules={[{ required: true }]}><Select options={options(actions[type]!)} /></Form.Item>
            <Form.Item name="args" label={t('Extra arguments (one per line)')}><Input.TextArea rows={3} /></Form.Item>
          </>
        )}
        {type === 'dotnet' && (
          <>
            <Form.Item name="project" label={t('Project or solution')}><Input placeholder="src/App/App.csproj" /></Form.Item>
            <Form.Item name="configuration" label={t('Configuration')}><Input placeholder="Release" /></Form.Item>
            <Form.Item name="runtime" label={t('Runtime identifier')}><Input placeholder="win-x64, linux-x64" /></Form.Item>
          </>
        )}
        {type === 'quality' && (
          <>
            <Form.Item name="maxFailedTests" label={t('Maximum failing tests')}><InputNumber min={0} /></Form.Item>
            <Form.Item name="minLineCoverage" label={t('Minimum line coverage %')}><InputNumber min={0} max={100} /></Form.Item>
            <Form.Item name="minBranchCoverage" label={t('Minimum branch coverage %')}><InputNumber min={0} max={100} /></Form.Item>
            <Form.Item name="noNewFailures" label={t('No new failures')} valuePropName="checked"><Switch /></Form.Item>
          </>
        )}
        {type === 'deploy' && (
          <>
            <Form.Item name="target" label={t('Deployment configuration name')} rules={[{ required: true }]}><Input /></Form.Item>
            <Form.Item name="artifact" label={t('Artifact name from this run')} rules={[{ required: true }]}><Input /></Form.Item>
          </>
        )}
        <Form.Item name="needs" label={t('Also needs (jobs)')}><Select mode="multiple" options={options(needs)} /></Form.Item>
        <Form.Item name="if" label={t('Condition')} extra={t('Examples: always(), failure(), branch == \'main\', params.publish == \'yes\'')}><Input /></Form.Item>
        <Form.Item name="env" label={t('Environment variables (KEY=value per line)')}><Input.TextArea rows={3} /></Form.Item>
        <Form.Item name="workingDirectory" label={t('Working directory')}><Input placeholder="." /></Form.Item>
        <Space size="large" wrap>
          <Form.Item name="timeoutSeconds" label={t('Timeout (seconds)')}><InputNumber min={1} /></Form.Item>
          <Form.Item name="retry" label={t('Retries')}><InputNumber min={0} max={10} /></Form.Item>
          <Form.Item name="continueOnError" label={t('Continue on error')} valuePropName="checked"><Switch /></Form.Item>
        </Space>
        <Form.Item name="artifacts" label={t('Artifacts (path | name | type, one per line)')}><Input.TextArea rows={3} placeholder="publish/app | app | build" /></Form.Item>
        {error && <div role="alert" style={{ color: '#cf1322' }}>{error}</div>}
      </Form>
    </Drawer>
  )
}
