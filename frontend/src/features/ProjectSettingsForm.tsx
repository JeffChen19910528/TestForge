import { Button, Card, Col, Form, Input, InputNumber, Row, Select, Switch } from 'antd'
import { useAction } from '../components/common'
import { useApi } from '../hooks/useApi'
import { api } from '../services/api'
import { formatPairs, parsePairs } from '../services/format'
import { categories, type Profile, type Project, type ProjectSettings } from '../types'
import { t } from '../i18n'

type Values = Omit<ProjectSettings, 'environment'> & { name: string; trusted: boolean; environmentText: string }

export function ProjectSettingsForm({ project, onSaved }: { project: Project; onSaved: () => void }) {
  const profiles = useApi<Profile[]>('/profiles')
  const act = useAction()
  const save = ({ name, trusted, environmentText, ...settings }: Values) =>
    act(async () => {
      await api.put(`/projects/${project.id}`, { name, trusted, settings: { ...settings, environment: parsePairs(environmentText ?? '') } })
      onSaved()
    }, t('Settings saved'))
  const frameworks = [...new Set(project.scan.targets.map((t) => t.framework))]
  const number = (name: (string | number)[], label: string, min = 0, extra?: string) => (
    <Col xs={24} md={8}><Form.Item name={name} label={t(label)} extra={extra && t(extra)}><InputNumber min={min} style={{ width: '100%' }} /></Form.Item></Col>
  )
  const toggle = (name: string | string[], label: string) => (
    <Col xs={12} md={8}><Form.Item name={name} label={t(label)} valuePropName="checked"><Switch /></Form.Item></Col>
  )
  return (
    <Form layout="vertical" onFinish={save}
      initialValues={{ ...project.settings, name: project.name, trusted: project.trusted, environmentText: formatPairs(project.settings.environment) }}>
      <Card title={t('General')} size="small">
        <Row gutter={16}>
          <Col xs={24} md={16}><Form.Item name="name" label={t('Project name')} rules={[{ required: true }]}><Input /></Form.Item></Col>
          {toggle('trusted', 'Trusted (may be executed)')}
        </Row>
      </Card>
      <Card title={t('Execution')} size="small" style={{ marginTop: 12 }}>
        <Row gutter={16}>
          {number(['timeoutSeconds'], 'Timeout per target (seconds)', 1)}
          {number(['retryCount'], 'Retries for failed tests', 0)}
          {number(['maxParallelTargets'], 'Parallel targets', 1)}
          {number(['maxMemoryMb'], 'Memory limit per process tree (MB)', 64, 'Applies to the test processes, not to TestForge; empty uses the default from Settings')}
          {toggle('collectCoverage', t('Collect coverage'))}
          <Col xs={24} md={8}><Form.Item name="environmentProfileId" label={t('Environment profile')}>
            <Select allowClear options={profiles.data?.map((p) => ({ value: p.id, label: p.name }))} />
          </Form.Item></Col>
          <Col xs={24} md={12}><Form.Item name="pythonPath" label={t('Python interpreter')} extra="Default: the project's .venv, else python on PATH"><Input /></Form.Item></Col>
          <Col xs={24} md={12}><Form.Item name="disabledFrameworks" label={t('Disabled frameworks')}>
            <Select mode="multiple" options={frameworks.map((f) => ({ value: f }))} />
          </Form.Item></Col>
          <Col xs={24}><Form.Item name="categoryOrder" label={t('Execution order of categories')} extra="Targets are ordered by the earliest category they contain">
            <Select mode="multiple" options={categories.map((c) => ({ value: c }))} />
          </Form.Item></Col>
          <Col xs={24}><Form.Item name="environmentText" label={t('Environment variables (KEY=value per line)')} extra="Use a profile for secrets">
            <Input.TextArea rows={3} />
          </Form.Item></Col>
        </Row>
      </Card>
      <Card title={t('Quality gate and coverage thresholds')} size="small" style={{ marginTop: 12 }}>
        <Row gutter={16}>
          {number(['qualityGate', 'maxFailedTests'], t('Maximum failing tests'))}
          {number(['qualityGate', 'minLineCoverage'], t('Minimum line coverage %'))}
          {number(['qualityGate', 'minBranchCoverage'], t('Minimum branch coverage %'))}
          {number(['qualityGate', 'maxDurationSeconds'], 'Maximum duration (seconds)')}
          {toggle(['qualityGate', 'noNewFailures'], t('No new failures'))}
          {toggle(['qualityGate', 'noNewSkipped'], t('No newly skipped tests'))}
          {toggle(['qualityGate', 'noCriticalFailures'], t('No critical failures'))}
        </Row>
      </Card>
      <Button type="primary" htmlType="submit" style={{ marginTop: 12 }}>{t('Save settings')}</Button>
    </Form>
  )
}
