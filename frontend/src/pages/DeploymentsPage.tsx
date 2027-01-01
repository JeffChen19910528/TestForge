import { Alert, Button, Form, Input, Modal, Popconfirm, Select, Space, Switch, Table, Tag } from 'antd'
import { useState } from 'react'
import { Loadable, Output, Page, StatusTag, useAction } from '../components/common'
import type { BuildArtifact } from '../features/pipelines/model'
import { useApi } from '../hooks/useApi'
import { api } from '../services/api'
import { when } from '../services/format'
import type { Project } from '../types'
import { t } from '../i18n'

interface Configuration { id: string; projectId: string; name: string; target: string; settings: Record<string, string>; isProduction: boolean; allowAutomatic: boolean; environmentProfileId?: string | null }
interface Run { id: string; state: string; startedAt: string; rolledBack: boolean; log: string; artifactId: string }

const fields: Record<string, [string, string, boolean][]> = {
  directory: [['path', 'Target directory', true]],
  iis: [['path', 'Site directory', true], ['appPool', 'Application pool', true]],
  'windows-service': [['path', 'Install directory', true], ['serviceName', 'Service name', true], ['executable', 'Executable inside the artifact', true], ['arguments', 'Arguments', false]],
  systemd: [['path', 'Install directory', true], ['serviceName', 'Unit name', true], ['executable', 'Executable inside the artifact', true], ['arguments', 'Arguments', false], ['scope', 'Scope (user or system)', false]],
  docker: [['image', 'Image name', true], ['containerName', 'Container name', true], ['ports', 'Ports (host:container, comma separated)', false], ['dockerfile', 'Dockerfile inside the artifact', false]],
}
const common: [string, string, boolean][] = [['healthUrl', 'Health check URL', false], ['healthTimeoutSeconds', 'Health check timeout (seconds)', false], ['rollback', "Rollback on failure ('false' disables)", false]]

function Editor({ value, projects, onClose, onSaved }: { value: Partial<Configuration>; projects: Project[]; onClose: () => void; onSaved: () => void }) {
  const act = useAction()
  const [form] = Form.useForm()
  const target = (Form.useWatch('target', form) as string | undefined) ?? value.target ?? 'directory'
  const production = Form.useWatch('isProduction', form) as boolean | undefined
  const save = async () => {
    const v = await form.validateFields()
    const settings = Object.fromEntries([...fields[target]!, ...common].map(([key]) => [key, String(v.settings?.[key] ?? '').trim()]).filter(([, x]) => x))
    const body = { ...value, ...v, target, settings, allowAutomatic: !!v.isProduction && !!v.allowAutomatic }
    await act(async () => {
      if (value.id) await api.put(`/deployments/${value.id}`, body)
      else await api.post('/deployments', body)
      onSaved()
    }, t('Deployment saved'))
  }
  return (
    <Modal open width={640} title={value.id ? t('Edit deployment') : t('New deployment')} okText={t('Save')} onOk={() => void save()} onCancel={onClose}>
      <Form form={form} layout="vertical" initialValues={{ target: 'directory', isProduction: false, ...value }}>
        <Form.Item name="projectId" label={t('Project')} rules={[{ required: true }]}><Select options={projects.map((p) => ({ value: p.id, label: p.name }))} /></Form.Item>
        <Form.Item name="name" label={t('Name')} rules={[{ required: true }]}><Input /></Form.Item>
        <Form.Item name="target" label={t('Target type')}><Select options={Object.keys(fields).map((k) => ({ value: k, label: k }))} /></Form.Item>
        {[...fields[target]!, ...common].map(([key, label, required]) => (
          <Form.Item key={`${target}-${key}`} name={['settings', key]} label={t(label)} rules={[{ required }]}><Input /></Form.Item>
        ))}
        <Space size="large">
          <Form.Item name="isProduction" label={t('Production')} valuePropName="checked"><Switch /></Form.Item>
          {production && <Form.Item name="allowAutomatic" label={t('Allow unattended deployment')} valuePropName="checked"><Switch /></Form.Item>}
        </Space>
      </Form>
    </Modal>
  )
}

function Deploy({ configuration, onClose }: { configuration: Configuration; onClose: () => void }) {
  const act = useAction()
  const artifacts = useApi<BuildArtifact[]>(`/pipeline-artifacts?projectId=${configuration.projectId}`)
  const history = useApi<Run[]>(`/deployments/${configuration.id}/history`)
  const [artifactId, setArtifact] = useState<string>()
  const [confirm, setConfirm] = useState('')
  const [busy, setBusy] = useState(false)
  const [last, setLast] = useState<Run>()
  const deploy = async () => {
    setBusy(true)
    await act(async () => {
      setLast(await api.post<Run>(`/deployments/${configuration.id}/deploy`, { artifactId, confirm }))
      history.reload()
    })
    setBusy(false)
  }
  return (
    <Modal open width={760} title={t('Deploy to {name}', { name: configuration.name })} footer={null} onCancel={onClose}>
      <Space orientation="vertical" style={{ width: '100%' }}>
        <Select aria-label={t('Artifact')} placeholder={t('Choose an artifact')} style={{ width: '100%' }} value={artifactId} onChange={setArtifact}
          options={(artifacts.data ?? []).filter((a) => a.type !== 'manifest' && a.type !== 'report').map((a) => ({ value: a.id, label: `${a.name} ${a.version} (${when(a.createdAt)})` }))} />
        {configuration.isProduction && (
          <>
            <Alert type="warning" showIcon title={t('This replaces a production release. Type "{name}" to confirm.', { name: configuration.name })} />
            <Input aria-label={t('Confirmation')} value={confirm} onChange={(e) => setConfirm(e.target.value)} />
          </>
        )}
        <Button type="primary" loading={busy} disabled={!artifactId || (configuration.isProduction && confirm !== configuration.name)} onClick={() => void deploy()}>{t('Deploy')}</Button>
        {last && <><div><StatusTag status={last.state} />{last.rolledBack && <Tag color="orange">{t('rolled back')}</Tag>}</div><Output text={last.log} height={240} /></>}
        <Table size="small" rowKey="id" dataSource={history.data ?? []} expandable={{ expandedRowRender: (r) => <Output text={r.log} height={200} /> }}
          columns={[{ title: t('Started'), render: (_, r) => when(r.startedAt) }, { title: t('State'), render: (_, r) => <StatusTag status={r.state} /> }, { title: t('Rolled back'), render: (_, r) => (r.rolledBack ? 'yes' : 'no') }]} />
      </Space>
    </Modal>
  )
}

export function DeploymentsPage() {
  const act = useAction()
  const list = useApi<Configuration[]>('/deployments')
  const projects = useApi<Project[]>('/projects')
  const [editing, setEditing] = useState<Partial<Configuration>>()
  const [deploying, setDeploying] = useState<Configuration>()
  return (
    <Page title={t('Deployments')} extra={<Button type="primary" onClick={() => setEditing({})}>{t('New deployment')}</Button>}>
      <Loadable loading={list.loading || projects.loading} error={list.error}>
        {() => (
          <Table size="small" rowKey="id" dataSource={list.data} columns={[
            { title: t('Name'), render: (_, c) => <Space>{c.name}{c.isProduction && <Tag color="red">{t('production')}</Tag>}</Space> },
            { title: t('Project'), render: (_, c) => projects.data?.find((p) => p.id === c.projectId)?.name },
            { title: t('Target'), dataIndex: 'target' },
            { title: t('Destination'), render: (_, c) => c.settings.path ?? c.settings.containerName },
            {
              title: t('Actions'),
              render: (_, c) => (
                <Space wrap>
                  <Button size="small" type="primary" onClick={() => setDeploying(c)}>{t('Deploy')}</Button>
                  <Button size="small" onClick={() => void act(async () => {
                    const { problems } = await api.post<{ problems: string[] }>(`/deployments/${c.id}/precheck`)
                    if (problems.length) throw new Error(problems.join(' '))
                  }, t('Pre-check passed'))}>{t('Check')}</Button>
                  <Button size="small" onClick={() => setEditing(c)}>{t('Edit')}</Button>
                  <Popconfirm title={t('Delete this configuration? Deployed files stay.')} okText={t('Delete')} onConfirm={() => act(async () => { await api.delete(`/deployments/${c.id}`); list.reload() })}>
                    <Button size="small" danger>{t('Delete')}</Button>
                  </Popconfirm>
                </Space>
              ),
            },
          ]} />
        )}
      </Loadable>
      {editing && <Editor value={editing} projects={projects.data ?? []} onClose={() => setEditing(undefined)} onSaved={() => { setEditing(undefined); list.reload() }} />}
      {deploying && <Deploy configuration={deploying} onClose={() => setDeploying(undefined)} />}
    </Page>
  )
}
