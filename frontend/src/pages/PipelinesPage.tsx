import { Button, Input, Modal, Popconfirm, Select, Space, Switch, Table, Tabs, Typography } from 'antd'
import { useState } from 'react'
import { Link, useNavigate } from 'react-router-dom'
import { Loadable, Page, Stats, StatusTag, useAction } from '../components/common'
import { AnalyticsView, type Analytics } from '../features/pipelines/AnalyticsView'
import type { Definition, JobRun, PipelineRun } from '../features/pipelines/model'
import { TriggersModal } from '../features/pipelines/TriggersModal'
import { useApi } from '../hooks/useApi'
import { api } from '../services/api'
import { duration, percent, when } from '../services/format'
import { t } from '../i18n'

interface Row { pipeline: { id: string; name: string; enabled: boolean; projectId: string }; project: string; last?: PipelineRun }
const states = ['Queued', 'Running', 'Passed', 'Failed', 'Cancelled', 'TimedOut', 'InfrastructureError', 'Interrupted']

function Compare({ ids, onClose }: { ids: string[]; onClose: () => void }) {
  const first = useApi<{ execution: PipelineRun; jobs: JobRun[] }>(`/pipeline-executions/${ids[0]}`)
  const second = useApi<{ execution: PipelineRun; jobs: JobRun[] }>(`/pipeline-executions/${ids[1]}`)
  const [a, b] = [first.data, second.data].sort((x, y) => (x?.execution.number ?? 0) - (y?.execution.number ?? 0))
  const names = [...new Set([...(a?.jobs ?? []), ...(b?.jobs ?? [])].map((j) => `${j.stage}/${j.name}`))]
  const find = (jobs: JobRun[] | undefined, name: string) => jobs?.find((j) => `${j.stage}/${j.name}` === name)
  const cell = (job?: JobRun) => (job ? <Space><StatusTag status={job.state} />{duration(job.durationMs)}</Space> : '-')
  return (
    <Modal open width={760} title={t('Compare runs')} footer={null} onCancel={onClose}>
      {a && b && (
        <Table
          size="small"
          pagination={false}
          rowKey="name"
          dataSource={names.map((name) => ({ name, a: find(a.jobs, name), b: find(b.jobs, name) }))}
          columns={[
            { title: t('Job'), dataIndex: 'name' },
            { title: `#${a.execution.number} (${a.execution.state})`, render: (_, r) => cell(r.a) },
            { title: `#${b.execution.number} (${b.execution.state})`, render: (_, r) => cell(r.b) },
            { title: t('Change'), render: (_, r) => (r.a && r.b ? `${r.b.durationMs >= r.a.durationMs ? '+' : '-'}${duration(Math.abs(r.b.durationMs - r.a.durationMs))}` : '-') },
          ]}
        />
      )}
    </Modal>
  )
}

function History({ pipelines }: { pipelines: Row[] }) {
  const [pipelineId, setPipeline] = useState<string>()
  const [state, setState] = useState<string>()
  const [search, setSearch] = useState('')
  const [selected, setSelected] = useState<string[]>([])
  const [comparing, setComparing] = useState(false)
  const query = new URLSearchParams({ ...(pipelineId && { pipelineId }), ...(state && { state }), ...(search && { search }) })
  const runs = useApi<{ execution: PipelineRun; pipeline: string }[]>(`/pipeline-executions?${query}`, () => 3000)
  return (
    <Space orientation="vertical" style={{ width: '100%' }}>
      <Space wrap>
        <Select allowClear aria-label={t('Filter by pipeline')} placeholder={t('All pipelines')} style={{ width: 220 }} value={pipelineId} onChange={setPipeline}
          options={pipelines.map((p) => ({ value: p.pipeline.id, label: p.pipeline.name }))} />
        <Select allowClear aria-label={t('Filter by state')} placeholder={t('Any state')} style={{ width: 180 }} value={state} onChange={setState} options={states.map((s) => ({ value: s, label: s }))} />
        <Input.Search allowClear aria-label={t('Search runs')} placeholder={t('Branch, commit, version')} onSearch={setSearch} style={{ width: 240 }} />
        <Button disabled={selected.length !== 2} onClick={() => setComparing(true)}>{t('Compare selected')}</Button>
      </Space>
      <Table
        size="small"
        rowKey={(r) => r.execution.id}
        loading={runs.loading}
        dataSource={runs.data ?? []}
        rowSelection={{ selectedRowKeys: selected, onChange: (keys) => setSelected(keys.slice(-2) as string[]) }}
        columns={[
          { title: t('Run'), render: (_, r) => <Link to={`/pipeline-runs/${r.execution.id}`}>{r.pipeline} #{r.execution.number}</Link> },
          { title: t('State'), render: (_, r) => <StatusTag status={r.execution.state} /> },
          { title: t('Trigger'), render: (_, r) => r.execution.trigger },
          { title: t('Branch'), render: (_, r) => r.execution.branch ?? '-' },
          { title: t('Version'), render: (_, r) => r.execution.version },
          { title: t('Queued'), render: (_, r) => when(r.execution.queuedAt) },
          { title: t('Duration'), sorter: (x, y) => x.execution.durationMs - y.execution.durationMs, render: (_, r) => duration(r.execution.durationMs || null) },
        ]}
      />
      {comparing && <Compare ids={selected} onClose={() => setComparing(false)} />}
    </Space>
  )
}

export function PipelinesPage() {
  const act = useAction()
  const navigate = useNavigate()
  const list = useApi<Row[]>('/pipelines', () => 3000)
  const analytics = useApi<Analytics>('/pipeline-analytics', () => 5000)
  const [running, setRunning] = useState<{ id: string; definition: Definition; values: Record<string, string> }>()
  const [triggers, setTriggers] = useState<{ id: string; name: string }>()

  const start = async (id: string, values: Record<string, string>) => {
    const run = await api.post<{ id: string }>(`/pipelines/${id}/run`, { parameters: values })
    navigate(`/pipeline-runs/${run.id}`)
  }
  const run = (id: string) =>
    void act(async () => {
      const { definition } = await api.get<{ definition: Definition }>(`/pipelines/${id}`)
      const deploys = definition.stages.some((s) => s.jobs.some((j) => j.type === 'deploy'))
      if (definition.parameters.length || deploys) {
        setRunning({ id, definition, values: Object.fromEntries(definition.parameters.map((p) => [p.name, p.default])) })
      } else await start(id, {})
    })

  const a = analytics.data
  return (
    <Page title={t('Pipelines')} extra={<Link to="/pipelines/new"><Button type="primary">{t('New pipeline')}</Button></Link>}>
      {a && (
        <Stats items={[
          { title: t('Pipelines'), value: a.pipelines },
          { title: t('Active runs'), value: a.active },
          { title: t('Successful'), value: a.passed },
          { title: t('Failed'), value: a.failed },
          { title: t('Success rate'), value: percent(a.successRate) },
          { title: t('Average time'), value: duration(a.averageDurationMs) },
        ]} />
      )}
      <Loadable loading={list.loading} error={list.error}>
        {() => (
          <Tabs items={[
            {
              key: 'list',
              label: t('Pipelines'),
              children: (
                <Table
                  size="small"
                  rowKey={(r) => r.pipeline.id}
                  dataSource={list.data}
                  columns={[
                    { title: t('Name'), render: (_, r) => <Link to={`/pipelines/${r.pipeline.id}/edit`}>{r.pipeline.name}</Link> },
                    { title: t('Project'), render: (_, r) => r.project },
                    { title: t('Last run'), render: (_, r) => (r.last ? <Link to={`/pipeline-runs/${r.last.id}`}><StatusTag status={r.last.state} />#{r.last.number}</Link> : <Typography.Text type="secondary">{t('never')}</Typography.Text>) },
                    { title: t('Enabled'), render: (_, r) => <Switch aria-label={`Enable ${r.pipeline.name}`} checked={r.pipeline.enabled} onChange={(enabled) => void act(async () => { await api.patch(`/pipelines/${r.pipeline.id}`, { enabled }); list.reload() })} /> },
                    {
                      title: t('Actions'),
                      render: (_, r) => (
                        <Space wrap>
                          <Button size="small" type="primary" disabled={!r.pipeline.enabled} onClick={() => run(r.pipeline.id)}>{t('Run')}</Button>
                          <Button size="small" onClick={() => setTriggers({ id: r.pipeline.id, name: r.pipeline.name })}>{t('Triggers')}</Button>
                          <Button size="small" onClick={() => void act(async () => { await api.post(`/pipelines/${r.pipeline.id}/duplicate`); list.reload() }, 'Duplicated (disabled)')}>{t('Duplicate')}</Button>
                          <Popconfirm title={t('Delete this pipeline, its history and artifacts?')} okText={t('Delete')} onConfirm={() => act(async () => { await api.delete(`/pipelines/${r.pipeline.id}`); list.reload() })}>
                            <Button size="small" danger>{t('Delete')}</Button>
                          </Popconfirm>
                        </Space>
                      ),
                    },
                  ]}
                />
              ),
            },
            { key: 'history', label: t('History'), children: <History pipelines={list.data!} /> },
            { key: 'analytics', label: t('Analytics'), children: a ? <AnalyticsView data={a} /> : null },
          ]} />
        )}
      </Loadable>
      {running && (
        <Modal open title={t('Run pipeline')} okText={t('Start')} onCancel={() => setRunning(undefined)} onOk={() => void act(async () => { await start(running.id, running.values); setRunning(undefined) })}>
          <Space orientation="vertical" style={{ width: '100%' }}>
            {Object.keys(running.values).filter((k) => k !== 'confirmDeploy').map((name) => (
              <label key={name}>{name}
                <Input aria-label={name} value={running.values[name]} onChange={(e) => setRunning({ ...running, values: { ...running.values, [name]: e.target.value } })} />
              </label>
            ))}
            {running.definition.stages.some((s) => s.jobs.some((j) => j.type === 'deploy')) && (
              <label>{t('To deploy to a production target, type its configuration name')}
                <Input aria-label={t('Confirm production deployment')} onChange={(e) => setRunning({ ...running, values: { ...running.values, confirmDeploy: e.target.value } })} />
              </label>
            )}
          </Space>
        </Modal>
      )}
      {triggers && <TriggersModal {...triggers} onClose={() => setTriggers(undefined)} />}
    </Page>
  )
}
