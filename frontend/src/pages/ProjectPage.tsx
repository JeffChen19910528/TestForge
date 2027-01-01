import { PlayCircleOutlined, ReloadOutlined } from '@ant-design/icons'
import { Alert, Button, Dropdown, Modal, Space, Tabs, Tag } from 'antd'
import { useState } from 'react'
import { useNavigate, useParams } from 'react-router-dom'
import { Loadable, Page, useAction } from '../components/common'
import { Definitions } from '../features/Definitions'
import { ProjectInfo } from '../features/ProjectInfo'
import { ProjectSettingsForm } from '../features/ProjectSettingsForm'
import { TestExplorer } from '../features/TestExplorer'
import { useApi } from '../hooks/useApi'
import { api } from '../services/api'
import { categories, type Execution, type Project, type RunMode, type TestCategory } from '../types'
import { t } from '../i18n'

export function ProjectPage() {
  const { id } = useParams()
  const { data: project, error, loading, reload } = useApi<Project>(`/projects/${id}`)
  const [version, setVersion] = useState(0)
  const [pending, setPending] = useState<{ mode: RunMode; categories?: TestCategory[]; testIds?: string[] }>()
  const act = useAction()
  const navigate = useNavigate()

  const start = (request: NonNullable<typeof pending>) =>
    act(async () => {
      const execution = await api.post<Execution>(`/projects/${id}/executions`, request)
      navigate(`/executions/${execution.id}`)
    })
  const run = (request: NonNullable<typeof pending>) => (project!.trusted ? void start(request) : setPending(request))
  const rescan = () => act(async () => { await api.post(`/projects/${id}/scan`); reload(); setVersion((v) => v + 1) }, t('Rescanned'))

  return (
    <Loadable loading={loading} error={error}>
      {() => (
        <Page
          title={<Space>{project!.name}{project!.trusted ? <Tag color="green">{t('Trusted')}</Tag> : <Tag>{t('Not trusted')}</Tag>}</Space>}
          extra={<>
            <Button icon={<ReloadOutlined />} onClick={rescan}>{t('Rescan')}</Button>
            <Dropdown menu={{ items: categories.map((c) => ({ key: c, label: t('{category} tests', { category: c }) })), onClick: ({ key }) => run({ mode: 'Category', categories: [key as TestCategory] }) }}>
              <Button>{t('Run category')}</Button>
            </Dropdown>
            <Button onClick={() => run({ mode: 'Failed' })}>{t('Run failed')}</Button>
            <Button onClick={() => run({ mode: 'Regression' })}>{t('Run regression')}</Button>
            <Button type="primary" icon={<PlayCircleOutlined />} onClick={() => run({ mode: 'All' })}>{t('Run all')}</Button>
          </>}
        >
          {project!.scan.missingDependencies.map((m) => <Alert key={m} type="warning" showIcon title={m} />)}
          {project!.scan.warnings.map((m) => <Alert key={m} type="info" showIcon title={m} />)}
          <Tabs items={[
            { key: 'tests', label: t('Test explorer'), children: <TestExplorer key={version} projectId={project!.id} onRun={(testIds) => run({ mode: 'Selected', testIds })} /> },
            { key: 'info', label: t('Discovery'), children: <ProjectInfo project={project!} /> },
            { key: 'api', label: t('API tests'), children: <Definitions projectId={project!.id} kind="suites" onChange={() => { reload(); setVersion((v) => v + 1) }} /> },
            { key: 'flows', label: t('Browser workflows'), children: <Definitions projectId={project!.id} kind="workflows" onChange={() => { reload(); setVersion((v) => v + 1) }} /> },
            { key: 'settings', label: t('Settings'), children: <ProjectSettingsForm project={project!} onSaved={reload} /> },
          ]} />
          <Modal
            title={t('Trust this project?')}
            open={pending !== undefined}
            okText={t('Trust and run')}
            onCancel={() => setPending(undefined)}
            onOk={async () => {
              const request = pending!
              setPending(undefined)
              if (await act(() => api.put(`/projects/${id}`, { trusted: true }))) { reload(); await start(request) }
            }}
          >
            <p>{t('Running tests executes code from')} <b>{project!.rootPath}</b> {t('with your user account, including build scripts and test setup.')}</p>
            <p>{t('Only continue if you trust where this code came from.')}</p>
          </Modal>
        </Page>
      )}
    </Loadable>
  )
}
