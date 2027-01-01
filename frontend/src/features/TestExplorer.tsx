import { Button, Descriptions, Drawer, Input, Select, Space, Switch, Table, Tree } from 'antd'
import { useMemo, useState } from 'react'
import { Loadable, Output, StatusTag, useAction } from '../components/common'
import { useApi } from '../hooks/useApi'
import { api } from '../services/api'
import { duration, when } from '../services/format'
import { categories, type ExecutionItem, type TestCase, type TestStatus } from '../types'
import { buildTree, filterTests } from './tree'
import { t } from '../i18n'

export function TestExplorer({ projectId, onRun }: { projectId: string; onRun: (ids: string[]) => void }) {
  const { data, error, loading, reload } = useApi<TestCase[]>(`/projects/${projectId}/tests`)
  const [search, setSearch] = useState('')
  const [category, setCategory] = useState<string>()
  const [status, setStatus] = useState<string>()
  const [checked, setChecked] = useState<string[]>([])
  const [open, setOpen] = useState<TestCase>()
  const [view, setView] = useState<'tree' | 'table'>('table')
  const tests = useMemo(() => filterTests(data ?? [], search, category, status), [data, search, category, status])

  return (
    <Loadable loading={loading} error={error}>
      {() => (
        <Space orientation="vertical" style={{ width: '100%' }} size="middle">
          <Space wrap>
            <Input.Search allowClear placeholder={t('Search tests')} onChange={(e) => setSearch(e.target.value)} style={{ width: 260 }} />
            <Select allowClear placeholder={t('Category')} style={{ width: 150 }} onChange={setCategory} options={categories.map((c) => ({ value: c }))} />
            <Select allowClear placeholder={t('Last status')} style={{ width: 190 }} onChange={setStatus}
              options={(['Passed', 'Failed', 'Skipped', 'TimedOut', 'InfrastructureError', 'NotRun'] as TestStatus[]).map((s) => ({ value: s }))} />
            <Select value={view} onChange={setView} style={{ width: 110 }} options={[{ value: 'table', label: t('Table') }, { value: 'tree', label: t('Tree') }]} />
            <Button disabled={checked.length === 0} onClick={() => onRun(checked)}>{t('Run selected ({count})', { count: checked.length })}</Button>
            <span>{t('{shown} of {total} tests', { shown: tests.length, total: data!.length })}</span>
          </Space>
          {view === 'tree' ? (
            <Tree checkable defaultExpandAll={data!.length < 200} height={600} treeData={buildTree(tests)}
              checkedKeys={checked}
              onCheck={(keys) => setChecked((keys as string[]).filter((k) => !k.startsWith('group:')))}
              onSelect={(_, { node }) => setOpen(data!.find((t) => t.id === node.key))} />
          ) : (
            <Table rowKey="id" size="small" dataSource={tests} scroll={{ x: true }} pagination={{ pageSize: 50, hideOnSinglePage: true }}
              rowSelection={{ selectedRowKeys: checked, onChange: (keys) => setChecked(keys as string[]), preserveSelectedRowKeys: true }}
              columns={[
                { title: t('Test'), sorter: (a, b) => a.name.localeCompare(b.name), render: (_, t) => <Button type="link" style={{ padding: 0, height: 'auto' }} onClick={() => setOpen(t)}>{t.name}</Button> },
                { title: t('Suite'), dataIndex: 'suite', sorter: (a, b) => a.suite.localeCompare(b.suite) },
                { title: t('Framework'), dataIndex: 'framework', sorter: (a, b) => a.framework.localeCompare(b.framework) },
                {
                  title: t('Category'), sorter: (a, b) => a.category.localeCompare(b.category), render: (_, t) => (
                    <Select size="small" value={t.category} style={{ width: 120 }} title={`Set by: ${t.categoryReason}`} options={categories.map((c) => ({ value: c }))}
                      onChange={async (value) => { await api.patch(`/tests/${t.id}`, { category: value }); reload() }} />
                  ),
                },
                { title: t('Status'), sorter: (a, b) => a.lastStatus.localeCompare(b.lastStatus), render: (_, t) => <StatusTag status={t.lastStatus} /> },
                { title: t('Duration'), sorter: (a, b) => (a.lastDurationMs ?? 0) - (b.lastDurationMs ?? 0), render: (_, t) => duration(t.lastDurationMs) },
                { title: t('Last run'), render: (_, t) => when(t.lastRunAt) },
              ]} />
          )}
          <TestDrawer test={open} onClose={() => setOpen(undefined)} onChanged={reload} />
        </Space>
      )}
    </Loadable>
  )
}

function TestDrawer({ test, onClose, onChanged }: { test?: TestCase; onClose: () => void; onChanged: () => void }) {
  const history = useApi<ExecutionItem[]>(test ? `/tests/${test.id}/history` : null)
  const source = useApi<{ path: string; line: number | null; start: number; lines: string[] }>(test?.sourceFile ? `/tests/${test.id}/source` : null)
  const act = useAction()
  const [critical, setCritical] = useState<Record<string, boolean>>({})
  return (
    <Drawer title={test?.name} open={test !== undefined} onClose={onClose} size="large">
      {test && (
        <Space orientation="vertical" style={{ width: '100%' }} size="large">
          <Descriptions column={1} size="small" bordered items={[
            { key: 'id', label: t('Test ID'), children: test.id },
            { key: 'key', label: t('Key'), children: test.key },
            { key: 'fw', label: t('Framework'), children: `${test.framework} (${test.target})` },
            { key: 'cat', label: t('Category'), children: `${test.category} (${test.categoryReason})` },
            { key: 'src', label: t('Source'), children: test.sourceFile ? `${test.sourceFile}:${test.sourceLine ?? ''}` : 'Unknown' },
            {
              key: 'crit', label: t('Critical'), children: <Switch checked={critical[test.id] ?? test.critical} onChange={(value) => act(async () => {
                await api.patch(`/tests/${test.id}`, { critical: value })
                setCritical((c) => ({ ...c, [test.id]: value }))
                onChanged()
              })} />,
            },
          ]} />
          {source.data && (
            <div>
              <div style={{ marginBottom: 4 }}>{source.data.path}</div>
              <Output text={source.data.lines.map((l, i) => `${String(source.data!.start + i).padStart(5)}  ${l}`).join('\n')} />
            </div>
          )}
          <Table rowKey="id" size="small" title={() => 'History'} dataSource={history.data} loading={history.loading} columns={[
            { title: t('When'), render: (_, i) => when(i.startedAt) },
            { title: t('Status'), render: (_, i) => <StatusTag status={i.status} /> },
            { title: t('Duration'), render: (_, i) => duration(i.durationMs) },
            { title: t('Error'), render: (_, i) => i.errorMessage?.split('\n')[0] },
          ]} />
        </Space>
      )}
    </Drawer>
  )
}
