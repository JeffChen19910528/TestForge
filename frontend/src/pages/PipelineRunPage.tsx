import { DownloadOutlined, StopOutlined } from '@ant-design/icons'
import { Alert, Button, Card, Descriptions, Space, Switch, Table, Typography } from 'antd'
import { useEffect, useRef, useState } from 'react'
import { Link, useParams } from 'react-router-dom'
import { Loadable, Output, Page, StatusTag, useAction } from '../components/common'
import { finished, type BuildArtifact, type JobRun, type PipelineRun } from '../features/pipelines/model'
import { useApi } from '../hooks/useApi'
import { api } from '../services/api'
import { bytes, duration, when } from '../services/format'
import { download } from '../services/session'
import { t } from '../i18n'

interface Detail { execution: PipelineRun; pipeline: string; project: string; jobs: JobRun[]; artifacts: BuildArtifact[] }

function JobLog({ job }: { job: JobRun }) {
  const [text, setText] = useState('')
  const state = useRef(job.state)
  state.current = job.state
  useEffect(() => {
    let cancelled = false
    let offset: number | undefined
    let timer: number | undefined
    setText('')
    const load = async () => {
      const done = finished(state.current)
      try {
        const chunk = await api.get<{ offset: number; text: string }>(`/jobs/${job.id}/log${offset === undefined ? '' : `?offset=${offset}`}`)
        if (cancelled) return
        offset = chunk.offset
        if (chunk.text) setText((t) => (t + chunk.text).slice(-400_000))
        // Keep reading while the job runs, and once more after it ends to pick up its last lines.
        if (!done || chunk.text) timer = window.setTimeout(load, 700)
      } catch {
        if (!cancelled) timer = window.setTimeout(load, 2000)
      }
    }
    void load()
    return () => {
      cancelled = true
      window.clearTimeout(timer)
    }
  }, [job.id])
  return <Output text={text || t('No output.')} height={420} />
}

export function PipelineRunPage() {
  const { id } = useParams()
  const act = useAction()
  const run = useApi<Detail>(`/pipeline-executions/${id}`, (d) => (finished(d.execution.state) ? null : 1000))
  const [selected, setSelected] = useState<string>()

  return (
    <Loadable loading={run.loading} error={run.error}>
      {() => {
        const { execution, jobs, artifacts, pipeline, project } = run.data!
        const stages = [...new Set(jobs.map((j) => j.stage))]
        const job = jobs.find((j) => j.id === selected) ?? jobs.find((j) => j.state === 'Running') ?? jobs.find((j) => ['Failed', 'TimedOut', 'InfrastructureError'].includes(j.state)) ?? jobs[0]
        return (
          <Page
            title={<Space>{pipeline} #{execution.number}<StatusTag status={execution.state} /></Space>}
            extra={
              <>
                <Space>{t('Keep')}<Switch aria-label={t('Pin run')} checked={execution.pinned} onChange={(pinned) => void act(async () => { await api.patch(`/pipeline-executions/${id}`, { pinned }); run.reload() })} /></Space>
                {!finished(execution.state) && (
                  <Button danger icon={<StopOutlined />} onClick={() => void act(async () => { await api.post(`/pipeline-executions/${id}/cancel`); run.reload() })}>{t('Cancel run')}</Button>
                )}
              </>
            }
          >
            {execution.error && <Alert type="error" showIcon title={execution.error} />}
            <Descriptions size="small" column={{ xs: 1, md: 3 }} items={[
              { key: 'p', label: t('Project'), children: project },
              { key: 't', label: t('Trigger'), children: execution.trigger },
              { key: 'v', label: t('Version'), children: execution.version },
              { key: 'b', label: t('Branch'), children: execution.branch ?? '-' },
              { key: 'c', label: t('Commit'), children: execution.commit?.slice(0, 10) ?? '-' },
              { key: 'd', label: t('Duration'), children: duration(execution.durationMs || null) },
              { key: 'q', label: t('Queued'), children: when(execution.queuedAt) },
            ]} />
            <div style={{ display: 'flex', gap: 12, overflowX: 'auto', alignItems: 'stretch' }}>
              {stages.map((stage) => (
                <Card key={stage} size="small" title={stage} style={{ minWidth: 220 }}>
                  <Space orientation="vertical" style={{ width: '100%' }}>
                    {jobs.filter((j) => j.stage === stage).map((j) => (
                      <Button key={j.id} block data-testid="job" type={j.id === job?.id ? 'primary' : 'default'} ghost={j.id === job?.id} onClick={() => setSelected(j.id)} style={{ height: 'auto', padding: 8 }}>
                        <Space wrap><span>{j.name}</span><StatusTag status={j.state} /><span>{j.startedAt ? duration(j.durationMs || null) : ''}</span></Space>
                      </Button>
                    ))}
                  </Space>
                </Card>
              ))}
            </div>
            {job && (
              <Card size="small" title={`${job.stage}/${job.name}`} extra={job.testExecutionId && <Link to={`/executions/${job.testExecutionId}`}>{t('Test results')}</Link>}>
                {job.attempts > 1 && <Typography.Paragraph>{t('Attempts: {count}', { count: job.attempts })}</Typography.Paragraph>}
                {job.error && <Alert type={job.state === 'Skipped' ? 'info' : 'error'} title={job.error} style={{ marginBottom: 8 }} />}
                <JobLog key={job.id} job={job} />
              </Card>
            )}
            <Card size="small" title={t('Artifacts')}>
              <Table size="small" rowKey="id" pagination={false} dataSource={artifacts} columns={[
                { title: t('Name'), dataIndex: 'name' },
                { title: t('Type'), dataIndex: 'type' },
                { title: t('Platform'), dataIndex: 'platform' },
                { title: t('Size'), render: (_, a) => bytes(a.size) },
                { title: 'SHA-256', render: (_, a) => <Typography.Text copyable={{ text: a.sha256 }} code>{a.sha256.slice(0, 12)}</Typography.Text> },
                { title: '', render: (_, a) => <Button size="small" aria-label={`Download ${a.name}`} icon={<DownloadOutlined />} onClick={() => void act(() => download(`/pipeline-artifacts/${a.id}`, a.name))} /> },
              ]} />
            </Card>
          </Page>
        )
      }}
    </Loadable>
  )
}
