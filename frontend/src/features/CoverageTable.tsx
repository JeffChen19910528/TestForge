import { Alert, Empty, Progress, Table } from 'antd'
import { ratio } from '../services/format'
import type { CoverageFile } from '../types'
import { t } from '../i18n'

const bar = (covered: number, total: number) => {
  const value = ratio(covered, total)
  return value === null ? 'n/a' : <span title={`${covered} of ${total}`}><Progress percent={Math.floor(value * 10) / 10} size="small" style={{ width: 150 }} /></span>
}

export function CoverageTable({ files }: { files: CoverageFile[] }) {
  if (files.length === 0) return <Empty description="Coverage is unavailable (which is not the same as 0%)" />
  const measured = files.flatMap((f) => (f.classes ?? []).map((c) => ({ ...c, file: f.file })))
  const uncovered = measured.filter((c) => c.linesCovered === 0)
  return (
    <>
    <Alert type={uncovered.length ? 'warning' : 'info'} showIcon style={{ marginBottom: 8 }}
      title={measured.length === 0 ? t('Class coverage: not reported by the coverage tools used (available for .NET and Python).')
        : t('Classes covered: {covered} of {total}', { covered: measured.length - uncovered.length, total: measured.length })}
      description={uncovered.length ? t('Uncovered classes: {names}', { names: uncovered.slice(0, 30).map((c) => c.name).join(', ') + (uncovered.length > 30 ? '…' : '') }) : undefined} />
    <Table expandable={{ rowExpandable: (f) => !!f.classes?.length, expandedRowRender: (f) => (
        <Table rowKey="name" size="small" pagination={false} dataSource={f.classes!} columns={[{ title: t('Class'), dataIndex: 'name' }, { title: t('Lines'), render: (_, c) => bar(c.linesCovered, c.linesTotal) }]} />
      ) }} rowKey="file" size="small" scroll={{ x: true }} pagination={{ pageSize: 50, hideOnSinglePage: true }} dataSource={files}
      columns={[
        { title: t('File'), dataIndex: 'file', sorter: (a, b) => a.file.localeCompare(b.file) },
        { title: t('Lines'), defaultSortOrder: 'ascend', sorter: (a, b) => (ratio(a.linesCovered, a.linesTotal) ?? 101) - (ratio(b.linesCovered, b.linesTotal) ?? 101), render: (_, f) => bar(f.linesCovered, f.linesTotal) },
        { title: t('Branches'), render: (_, f) => bar(f.branchesCovered, f.branchesTotal) },
        { title: t('Methods'), render: (_, f) => bar(f.methodsCovered, f.methodsTotal) },
        { title: t('Uncovered lines'), render: (_, f) => f.uncoveredLines.slice(0, 30).join(', ') + (f.uncoveredLines.length > 30 ? '…' : '') },
      ]} />
    </>
  )
}
