import { Alert, Button, Card, Form, Input, InputNumber, Popconfirm, Space, Switch, Table, Tabs, Tag } from 'antd'
import { useState } from 'react'
import { Loadable, Page, useAction } from '../components/common'
import { CleanupPanel } from '../features/CleanupPanel'
import { useApi } from '../hooks/useApi'
import { api } from '../services/api'
import { session } from '../services/session'
import { formatPairs, parsePairs } from '../services/format'
import type { Profile } from '../types'
import { t } from '../i18n'

export function SettingsPage() {
  return (
    <Page title={t('Settings')}>
      <Tabs items={[
        { key: 'general', label: t('General'), children: <General /> },
        { key: 'cleanup', label: t('Data cleanup'), children: <CleanupPanel /> },
        { key: 'env', label: t('Environment profiles'), children: <Profiles /> },
        { key: 'doctor', label: t('Tools & frameworks'), children: <DoctorPanel /> },
      ]} />
    </Page>
  )
}

function General() {
  const { data, error, loading } = useApi<Record<string, number>>('/settings')
  const act = useAction()
  const field = (name: string, label: string, min: number) => <Form.Item name={name} label={label}><InputNumber min={min} style={{ width: 220 }} /></Form.Item>
  return (
    <Loadable loading={loading} error={error}>
      {() => (
        <Form layout="vertical" initialValues={data} onFinish={(values) => act(() => api.put('/settings', values), t('Settings saved'))}>
          {field('maxParallelExecutions', 'Parallel executions', 1)}
          {field('maxParallelPipelines', 'Parallel pipeline runs', 1)}
          {field('maxParallelJobs', 'Parallel jobs per pipeline run', 1)}
          {field('flakyWindow', 'Flaky detection window (results)', 2)}
          {field('artifactRetentionDays', 'Keep artifacts (days, 0 = forever)', 0)}
          {field('logRetentionDays', 'Keep logs (days, 0 = forever)', 0)}
          {field('recordRetentionDays', 'Keep execution records (days, 0 = forever)', 0)}
          {field('keepLatestPerProject', 'Always keep the latest runs per project', 1)}
          {field('defaultMaxMemoryMb', 'Default memory limit for test processes (MB)', 64)}
          {field('minFreeSpaceMb', 'Minimum free disk space to start a run (MB)', 0)}
          <Alert type="info" showIcon style={{ marginBottom: 12 }} title={t('Timeout, retries, coverage thresholds and quality gates are set per project, under the project\'s Settings tab.')} />
          <Space><Button type="primary" htmlType="submit">{t('Save')}</Button><Button onClick={() => session.clear()}>{t('Sign out')}</Button></Space>
        </Form>
      )}
    </Loadable>
  )
}

interface Draft { id?: string; name: string; isProduction: boolean; hosts: string; variables: string; secrets: string }

function Profiles() {
  const { data, error, loading, reload } = useApi<Profile[]>('/profiles')
  const [draft, setDraft] = useState<Draft>()
  const act = useAction()
  const save = (values: Draft) => act(async () => {
    const body = {
      name: values.name, isProduction: values.isProduction, allowedHosts: (values.hosts ?? '').split(/[\s,]+/).filter(Boolean),
      variables: parsePairs(values.variables ?? ''), secrets: parsePairs(values.secrets ?? ''),
    }
    if (draft!.id) await api.put(`/profiles/${draft!.id}`, body)
    else await api.post('/profiles', body)
    setDraft(undefined)
    reload()
  }, t('Profile saved'))

  if (draft)
    return (
      <Card size="small" title={draft.id ? t('Edit profile') : t('New profile')}>
        <Form layout="vertical" initialValues={draft} onFinish={save}>
          <Form.Item name="name" label={t('Profile name')} rules={[{ required: true }]}><Input /></Form.Item>
          <Form.Item name="isProduction" label={t('Production environment')} valuePropName="checked" extra="Blocks every request except GET, HEAD and OPTIONS"><Switch /></Form.Item>
          <Form.Item name="hosts" label={t('Allowed external hosts')} extra="API and browser workflow tests may only reach loopback and these hosts"><Input placeholder="staging.example.test" /></Form.Item>
          <Form.Item name="variables" label={t('Variables (KEY=value per line)')}><Input.TextArea rows={4} /></Form.Item>
          <Form.Item name="secrets" label="Secrets (KEY=value per line)" extra="Encrypted at rest and masked in logs and reports. Keep ******** to leave a value unchanged."><Input.TextArea rows={3} /></Form.Item>
          <Space><Button type="primary" htmlType="submit">{t('Save profile')}</Button><Button onClick={() => setDraft(undefined)}>{t('Cancel')}</Button></Space>
        </Form>
      </Card>
    )
  return (
    <Loadable loading={loading} error={error}>
      {() => (
        <Space orientation="vertical" style={{ width: '100%' }}>
          <Button onClick={() => setDraft({ name: '', isProduction: false, hosts: '', variables: '', secrets: '' })}>{t('New profile')}</Button>
          <Table rowKey="id" dataSource={data} pagination={false} columns={[
            { title: t('Name'), render: (_, p) => <Space>{p.name}{p.isProduction && <Tag color="red">{t('production')}</Tag>}</Space> },
            { title: t('Allowed hosts'), render: (_, p) => p.allowedHosts.join(', ') || 'loopback only' },
            {
              title: t('Actions'), render: (_, p) => (
                <Space>
                  <Button size="small" onClick={() => setDraft({ id: p.id, name: p.name, isProduction: p.isProduction, hosts: p.allowedHosts.join(' '), variables: formatPairs(p.variables), secrets: formatPairs(p.secrets) })}>{t('Edit')}</Button>
                  <Popconfirm title={t('Delete profile?')} onConfirm={() => act(async () => { await api.delete(`/profiles/${p.id}`); reload() })}><Button size="small" danger>{t('Delete')}</Button></Popconfirm>
                </Space>
              ),
            },
          ]} />
        </Space>
      )}
    </Loadable>
  )
}

function DoctorPanel() {
  type Check = { name: string; ok: boolean; detail: string }
  const tools = useApi<Check[]>('/doctor?part=tools')
  const browsers = useApi<Check[]>('/doctor?part=browsers')
  const reload = () => { tools.reload(); browsers.reload() }
  return (
    <Loadable loading={tools.loading} error={tools.error ?? browsers.error}>
      {() => (
        <Space orientation="vertical" style={{ width: '100%' }}>
          <Button onClick={reload}>{t('Check again')}</Button>
          {browsers.loading && <Alert type="info" showIcon title={t('Starting the browsers. The first start after a reboot can take a minute.')} />}
          <Table rowKey="name" pagination={false} dataSource={[...(tools.data ?? []), ...(browsers.data ?? [])]} columns={[
            { title: t('Component'), dataIndex: 'name' },
            { title: t('Status'), render: (_, c) => (c.ok ? <Tag color="green">{t('Available')}</Tag> : <Tag color="gold">{t('Missing')}</Tag>) },
            { title: t('Detail'), dataIndex: 'detail' },
          ]} />
        </Space>
      )}
    </Loadable>
  )
}
