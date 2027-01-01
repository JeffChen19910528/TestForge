import { ArrowDownOutlined, ArrowUpOutlined, DeleteOutlined, EditOutlined, PlusOutlined } from '@ant-design/icons'
import { Alert, Button, Card, Input, InputNumber, Select, Space, Switch, Tabs, Tag, Typography, Upload } from 'antd'
import { useEffect, useState } from 'react'
import { useNavigate, useParams, useSearchParams } from 'react-router-dom'
import { Page, useAction } from '../components/common'
import { JobDrawer } from '../features/pipelines/JobDrawer'
import { lines, move, newDefinition, newJob, removeStage, renameStage, uniqueName, type Definition, type Job, type Stage } from '../features/pipelines/model'
import { useApi } from '../hooks/useApi'
import { api } from '../services/api'
import { formatPairs, parsePairs } from '../services/format'
import type { Project } from '../types'
import { t } from '../i18n'

interface Parsed { valid: boolean; problems: { message: string; line?: number }[]; definition?: Definition; order: string[][] }
const toYaml = async (definition: Definition) => (await api.post<{ yaml: string }>('/pipeline-tools/yaml', definition)).yaml
const parse = (yaml: string) => api.post<Parsed>('/pipeline-tools/parse', { yaml })

function Field({ label, children }: { label: string; children: React.ReactNode }) {
  return (
    <label style={{ display: 'flex', flexDirection: 'column', gap: 4, minWidth: 220, flex: 1 }}>
      <Typography.Text type="secondary">{label}</Typography.Text>
      {children}
    </label>
  )
}

/** Keeps what is typed while it is not yet valid, and reports it when focus leaves. */
function Draft({ label, value, onCommit, rows }: { label: string; value: string; onCommit: (v: string) => void; rows?: number }) {
  const [text, setText] = useState(value)
  useEffect(() => setText(value), [value])
  const props = { 'aria-label': label, value: text, onChange: (e: { target: { value: string } }) => setText(e.target.value), onBlur: () => text !== value && onCommit(text) }
  return <Field label={label}>{rows ? <Input.TextArea rows={rows} {...props} /> : <Input {...props} />}</Field>
}

export function DesignerPage() {
  const { id } = useParams()
  const [search] = useSearchParams()
  const navigate = useNavigate()
  const act = useAction()
  const projects = useApi<Project[]>('/projects')
  const [projectId, setProjectId] = useState(search.get('project') ?? undefined)
  const [definition, setDefinition] = useState<Definition>()
  const [tab, setTab] = useState('visual')
  const [yaml, setYaml] = useState('')
  const [result, setResult] = useState<Parsed>()
  const [editing, setEditing] = useState<{ stage: number; job: number }>()
  const [dirty, setDirty] = useState(false)

  useEffect(() => {
    if (!id) {
      setDefinition(newDefinition())
      return
    }
    void act(async () => {
      const saved = await api.get<{ pipeline: { projectId: string; yaml: string }; definition: Definition }>(`/pipelines/${id}`)
      setProjectId(saved.pipeline.projectId)
      setDefinition(saved.definition)
      setYaml(saved.pipeline.yaml)
      setDirty(false)
    })
  }, [id, act])

  if (!definition) return null
  const change = (next: Definition) => {
    setDefinition(next)
    setDirty(true)
    setResult(undefined)
  }
  const setStage = (index: number, stage: Stage) => change({ ...definition, stages: definition.stages.map((s, i) => (i === index ? stage : s)) })
  const setTriggers = (patch: Partial<Definition['triggers']>) => change({ ...definition, triggers: { ...definition.triggers, ...patch } })
  const allJobs = definition.stages.flatMap((s) => s.jobs.map((j) => `${s.name}/${j.name}`))

  /** The YAML of whatever is being edited; visual edits are serialized, typed YAML is used as is. */
  const currentYaml = () => (tab === 'yaml' ? Promise.resolve(yaml) : toYaml(definition))

  const switchTab = (next: string) =>
    void act(async () => {
      if (next === 'yaml') {
        if (dirty || !yaml) setYaml(await toYaml(definition))
      } else if (tab === 'yaml') {
        const parsed = await parse(yaml)
        if (!parsed.valid) {
          setResult(parsed)
          throw new Error('Fix the YAML before returning to the visual editor.')
        }
        setDefinition(parsed.definition!)
      }
      setTab(next)
    })

  const validate = () => act(async () => setResult(await parse(await currentYaml())))
  const save = () =>
    act(async () => {
      if (!projectId) throw new Error('Choose a project.')
      const text = await currentYaml()
      const parsed = await parse(text)
      setResult(parsed)
      if (!parsed.valid) throw new Error('The pipeline is not valid.')
      const body = { projectId, yaml: text }
      if (id) await api.put(`/pipelines/${id}`, body)
      else navigate(`/pipelines/${(await api.post<{ id: string }>('/pipelines', body)).id}/edit`, { replace: true })
      setYaml(text)
      setDefinition(parsed.definition!)
      setDirty(false)
    }, t('Pipeline saved'))
  const exportYaml = () =>
    void act(async () => {
      const url = URL.createObjectURL(new Blob([await currentYaml()], { type: 'application/yaml' }))
      Object.assign(document.createElement('a'), { href: url, download: `${definition.name}.yml` }).click()
      setTimeout(() => URL.revokeObjectURL(url), 10_000)
    })
  const importYaml = (file: File) => {
    void act(async () => {
      const text = await file.text()
      const parsed = await parse(text)
      setResult(parsed)
      setYaml(text)
      setDirty(true)
      if (parsed.valid) setDefinition(parsed.definition!)
      else setTab('yaml')
    })
    return false
  }

  const refTrigger = (key: 'commit' | 'branch' | 'push', label: string) => (
    <Space wrap align="end">
      <Switch aria-label={label} checked={!!definition.triggers[key]} onChange={(on) => setTriggers({ [key]: on ? { branches: [] } : null })} />
      <span>{label}</span>
      {definition.triggers[key] && (
        <Draft label={t('{label} branches (one per line, empty = all)', { label })} rows={2} value={definition.triggers[key]!.branches.join('\n')} onCommit={(v) => setTriggers({ [key]: { branches: lines(v) } })} />
      )}
    </Space>
  )

  const visual = (
    <Space orientation="vertical" size="middle" style={{ width: '100%' }}>
      <Card size="small" title={t('Pipeline')}>
        <Space wrap align="start" style={{ width: '100%' }}>
          <Draft label={t('Pipeline name')} value={definition.name} onCommit={(name) => change({ ...definition, name })} />
          <Draft label={t('Release version ({{number}} is the run number)')} value={definition.releaseVersion ?? ''} onCommit={(v) => change({ ...definition, releaseVersion: v || null })} />
          <Field label={t('Workspace')}>
            <Select aria-label={t('Workspace')} value={definition.workspace} onChange={(workspace) => change({ ...definition, workspace })}
              options={[{ value: 'copy', label: t('Copy of the project') }, { value: 'commit', label: t('Clean checkout of the commit') }]} />
          </Field>
          <Field label={t('Parallel jobs limit')}>
            <InputNumber aria-label={t('Parallel jobs limit')} min={1} max={32} value={definition.concurrency.maxParallelJobs ?? null} onChange={(v) => change({ ...definition, concurrency: { maxParallelJobs: v } })} />
          </Field>
          <Draft label={t('Environment profile name')} value={definition.profile ?? ''} onCommit={(v) => change({ ...definition, profile: v || null })} />
          <Draft label={t('Environment (KEY=value)')} rows={2} value={formatPairs(definition.env)} onCommit={(v) => void act(async () => change({ ...definition, env: parsePairs(v) }))} />
          <Draft label={t('Parameters (name=default)')} rows={2} value={formatPairs(Object.fromEntries(definition.parameters.map((p) => [p.name, p.default])))}
            onCommit={(v) => void act(async () => change({ ...definition, parameters: Object.entries(parsePairs(v)).map(([name, value]) => ({ required: false, ...definition.parameters.find((p) => p.name === name), name, default: value })) }))} />
        </Space>
      </Card>

      <Card size="small" title={t('Triggers')}>
        <Space orientation="vertical" style={{ width: '100%' }}>
          <Space><Switch aria-label={t('Manual')} checked={definition.triggers.manual} onChange={(manual) => setTriggers({ manual })} /><span>{t('Manual')}</span></Space>
          {refTrigger('commit', t('Git commit'))}
          {refTrigger('branch', t('New branch'))}
          {refTrigger('push', t('Push or fetch'))}
          <Space wrap align="end">
            <Draft label={t('Watched files (patterns, one per line)')} rows={2} value={(definition.triggers.files?.paths ?? []).join('\n')}
              onCommit={(v) => setTriggers({ files: lines(v).length ? { paths: lines(v), debounceSeconds: definition.triggers.files?.debounceSeconds ?? 5 } : null })} />
            <Draft label={t('Schedules (cron or \'every N\', one per line)')} rows={2}
              value={definition.triggers.schedule.map((s) => s.cron ?? `every ${s.everyMinutes}`).join('\n')}
              onCommit={(v) => setTriggers({ schedule: lines(v).map((l) => (/^every \d+$/.test(l) ? { everyMinutes: Number(l.slice(6)) } : { cron: l })) })} />
          </Space>
          <Space><Switch aria-label={t('Local webhook')} checked={definition.triggers.webhook} onChange={(webhook) => setTriggers({ webhook })} /><span>{t('Local webhook')}</span></Space>
        </Space>
      </Card>

      {definition.stages.map((stage, s) => (
        <Card
          key={s}
          size="small"
          data-testid="stage"
          title={<Space>{t('Stage {number}', { number: s + 1 })}<Tag>{stage.parallel ? t('parallel jobs') : t('sequential jobs')}</Tag></Space>}
          extra={
            <Space>
              <Button size="small" aria-label={`Move stage ${stage.name} up`} icon={<ArrowUpOutlined />} disabled={s === 0} onClick={() => change({ ...definition, stages: move(definition.stages, s, -1) })} />
              <Button size="small" aria-label={`Move stage ${stage.name} down`} icon={<ArrowDownOutlined />} disabled={s === definition.stages.length - 1} onClick={() => change({ ...definition, stages: move(definition.stages, s, 1) })} />
              <Button size="small" danger aria-label={`Delete stage ${stage.name}`} icon={<DeleteOutlined />} onClick={() => change(removeStage(definition, s))} />
            </Space>
          }
        >
          <Space wrap align="end" style={{ width: '100%', marginBottom: 12 }}>
            <Draft label={t('Stage {number} name', { number: s + 1 })} value={stage.name} onCommit={(name) => change(renameStage(definition, s, name))} />
            <Field label={t('Runs after')}>
              <Select aria-label={`Stage ${s + 1} runs after`} mode="multiple" placeholder={t('the previous stage')} value={stage.dependsOn ?? []}
                onChange={(v) => setStage(s, { ...stage, dependsOn: v.length ? v : null })} options={definition.stages.filter((_, i) => i !== s).map((x) => ({ value: x.name, label: x.name }))} />
            </Field>
            <Draft label={t('Stage {number} condition', { number: s + 1 })} value={stage.if ?? ''} onCommit={(v) => setStage(s, { ...stage, if: v || null })} />
            <Space><Switch aria-label={`Stage ${s + 1} parallel`} checked={stage.parallel} onChange={(parallel) => setStage(s, { ...stage, parallel })} />{t('Parallel')}</Space>
          </Space>
          {stage.jobs.map((job, j) => (
            <div key={j} style={{ display: 'flex', justifyContent: 'space-between', gap: 8, padding: '6px 0', borderTop: '1px solid #f0f0f0', flexWrap: 'wrap' }}>
              <Space wrap>
                <Typography.Text strong>{job.name}</Typography.Text>
                <Tag color="blue">{job.type}</Tag>
                <Typography.Text type="secondary" ellipsis style={{ maxWidth: 360 }}>{job.command ?? job.action ?? job.categories.join(', ')}</Typography.Text>
              </Space>
              <Space>
                <Button size="small" aria-label={`Edit job ${job.name}`} icon={<EditOutlined />} onClick={() => setEditing({ stage: s, job: j })} />
                <Button size="small" aria-label={`Move job ${job.name} up`} icon={<ArrowUpOutlined />} disabled={j === 0} onClick={() => setStage(s, { ...stage, jobs: move(stage.jobs, j, -1) })} />
                <Button size="small" danger aria-label={`Delete job ${job.name}`} icon={<DeleteOutlined />} onClick={() => setStage(s, { ...stage, jobs: stage.jobs.filter((_, i) => i !== j) })} />
              </Space>
            </div>
          ))}
          <Button size="small" icon={<PlusOutlined />} style={{ marginTop: 8 }}
            onClick={() => setStage(s, { ...stage, jobs: [...stage.jobs, newJob(uniqueName('job', stage.jobs.map((x) => x.name)))] })}>
            {t('Add job')}
          </Button>
        </Card>
      ))}
      <Button icon={<PlusOutlined />} onClick={() => change({ ...definition, stages: [...definition.stages, { name: uniqueName('stage', definition.stages.map((x) => x.name)), parallel: false, jobs: [newJob('job')] }] })}>
        {t('Add stage')}
      </Button>
    </Space>
  )

  const saveJob = (job: Job) => {
    const stage = definition.stages[editing!.stage]!
    setStage(editing!.stage, { ...stage, jobs: stage.jobs.map((x, i) => (i === editing!.job ? job : x)) })
    setEditing(undefined)
  }

  return (
    <Page
      title={id ? t('Edit pipeline') : t('New pipeline')}
      extra={
        <>
          <Select aria-label={t('Project')} placeholder={t('Project')} style={{ minWidth: 200 }} value={projectId} disabled={!!id} onChange={setProjectId}
            options={(projects.data ?? []).map((p) => ({ value: p.id, label: p.name }))} />
          <Upload accept=".yml,.yaml" showUploadList={false} beforeUpload={importYaml}><Button>{t('Import YAML')}</Button></Upload>
          <Button onClick={exportYaml}>{t('Export YAML')}</Button>
          <Button onClick={() => void validate()}>{t('Validate')}</Button>
          <Button type="primary" onClick={() => void save()}>{t('Save')}</Button>
        </>
      }
    >
      {result && !result.valid && (
        <Alert type="error" showIcon title={t('The pipeline is not valid')} description={<ul>{result.problems.map((p, i) => <li key={i}>{p.line ? t('Line {line}: ', { line: p.line }) : ''}{p.message}</li>)}</ul>} />
      )}
      {result?.valid && (
        <Alert type="success" showIcon title={t('Valid. Execution order:')} description={<ol data-testid="order">{result.order.map((wave, i) => <li key={i}>{wave.join('  |  ')}</li>)}</ol>} />
      )}
      <Tabs
        activeKey={tab}
        onChange={switchTab}
        items={[
          { key: 'visual', label: t('Designer'), children: visual },
          {
            key: 'yaml',
            label: 'YAML',
            children: (
              <Input.TextArea aria-label={t('Pipeline YAML')} rows={28} style={{ fontFamily: 'monospace' }} value={yaml} spellCheck={false}
                onChange={(e) => { setYaml(e.target.value); setDirty(true); setResult(undefined) }} />
            ),
          },
        ]}
      />
      {editing && (
        <JobDrawer job={definition.stages[editing.stage]!.jobs[editing.job]!} needs={allJobs.filter((x) => x !== `${definition.stages[editing.stage]!.name}/${definition.stages[editing.stage]!.jobs[editing.job]!.name}`)}
          onClose={() => setEditing(undefined)} onSave={saveJob} />
      )}
    </Page>
  )
}
