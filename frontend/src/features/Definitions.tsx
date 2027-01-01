import { Alert, Button, Input, Popconfirm, Space, Table, Upload } from 'antd'
import { useState } from 'react'
import { Loadable, useAction } from '../components/common'
import { useApi } from '../hooks/useApi'
import { api } from '../services/api'
import type { Definition } from '../types'
import { ApiSuiteEditor } from './ApiSuiteEditor'
import { WorkflowEditor } from './WorkflowEditor'
import { t } from '../i18n'

const workflowTemplate = JSON.stringify({
  browser: 'chromium', viewportWidth: 1280, viewportHeight: 720, deviceScaleFactor: 1, navigationTimeoutMs: 30000, actionTimeoutMs: 10000,
  steps: [{ action: 'goto', url: 'http://localhost:3000/' }, { action: 'expectTitle', value: 'My app' }, { action: 'screenshot' }],
}, null, 2)

type Draft = { id?: string; name: string; definition: string }

export function Definitions({ projectId, kind, onChange }: { projectId: string; kind: 'suites' | 'workflows'; onChange: () => void }) {
  const base = `/projects/${projectId}/${kind}`
  const { data, error, loading, reload } = useApi<Definition[]>(base)
  const openapi = useApi<{ file: string; definition: string | null; error: string | null }[]>(kind === 'suites' ? `/projects/${projectId}/openapi` : null)
  const [draft, setDraft] = useState<Draft>()
  const act = useAction()
  const changed = () => { reload(); onChange() }

  const save = () => act(async () => {
    const body = { name: draft!.name, definition: draft!.definition }
    if (draft!.id) await api.put(`${base}/${draft!.id}`, body)
    else await api.post(base, body)
    setDraft(undefined)
    changed()
  }, t('Saved'))

  if (draft)
    return (
      <Space orientation="vertical" style={{ width: '100%' }}>
        <Input addonBefore={t('Name')} aria-label={t('Definition name')} value={draft.name} onChange={(e) => setDraft({ ...draft, name: e.target.value })} />
        {kind === 'suites'
          ? <ApiSuiteEditor value={draft.definition} onChange={(definition) => setDraft({ ...draft, definition })} />
          : (
            <>
              <Alert type="info" title={t('Only loopback and hosts allowed by the environment profile are reachable.')} />
              <WorkflowEditor value={draft.definition} onChange={(definition) => setDraft({ ...draft, definition })} />
            </>
          )}
        <Space>
          <Button type="primary" onClick={save}>{t('Save')}</Button>
          <Button onClick={() => setDraft(undefined)}>{t('Cancel')}</Button>
        </Space>
      </Space>
    )

  return (
    <Loadable loading={loading} error={error}>
      {() => (
        <Space orientation="vertical" style={{ width: '100%' }}>
          <Space wrap>
            <Button onClick={() => setDraft({ name: '', definition: kind === 'suites' ? JSON.stringify({ baseUrl: 'http://localhost:5000', tests: [] }, null, 2) : workflowTemplate })}>
              {kind === 'suites' ? t('New API suite') : t('New workflow')}
            </Button>
            {kind === 'suites' && (
              <Upload accept=".json" showUploadList={false} beforeUpload={(file) => {
                void act(async () => {
                  const result = await api.post<{ tests: number; warnings: string[] }>(`/projects/${projectId}/import/postman`, await file.text())
                  changed()
                  if (result.warnings.length) throw new Error(t('Imported {count} test(s) with warnings: {warnings}', { count: result.tests, warnings: result.warnings.join(' ') }))
                }, t('Collection imported'))
                return false
              }}>
                <Button>{t('Import Postman collection')}</Button>
              </Upload>
            )}
            {openapi.data?.map((spec) => spec.definition ? (
              <Button key={spec.file} onClick={() => setDraft({ name: `OpenAPI ${spec.file}`, definition: spec.definition! })}>{t('Create from {file}', { file: spec.file })}</Button>
            ) : <Alert key={spec.file} type="warning" title={`${spec.file}: ${spec.error}`} />)}
          </Space>
          <Table rowKey="id" dataSource={data} pagination={false} locale={{ emptyText: t('None saved here. Files in the project are picked up automatically.') }} columns={[
            { title: t('Name'), dataIndex: 'name' },
            {
              title: t('Actions'), render: (_, d) => (
                <Space>
                  <Button size="small" onClick={() => setDraft(d)}>{t('Edit')}</Button>
                  <Popconfirm title={t('Delete?')} onConfirm={() => act(async () => { await api.delete(`${base}/${d.id}`); changed() })}>
                    <Button size="small" danger>{t('Delete')}</Button>
                  </Popconfirm>
                </Space>
              ),
            },
          ]} />
        </Space>
      )}
    </Loadable>
  )
}
