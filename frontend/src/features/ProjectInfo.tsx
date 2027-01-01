import { Descriptions, Table } from 'antd'
import { when } from '../services/format'
import type { Project } from '../types'
import { t } from '../i18n'

export function ProjectInfo({ project }: { project: Project }) {
  const list = (values: string[]) => (values.length ? values.join(', ') : t('None found'))
  return (
    <>
      <Descriptions bordered column={1} size="small" items={[
        { key: 'root', label: t('Project root'), children: project.rootPath },
        { key: 'lang', label: t('Languages'), children: list(project.scan.languages) },
        { key: 'count', label: t('Test targets'), children: project.scan.targets.length },
        { key: 'files', label: t('Project files'), children: list(project.scan.projectFiles) },
        { key: 'deps', label: t('Dependencies'), children: list(project.scan.dependencies) },
        { key: 'entry', label: t('Entry points'), children: list(project.scan.entryPoints) },
        { key: 'api', label: t('API specifications'), children: list(project.scan.apiSpecifications) },
        { key: 'cov', label: t('Coverage configuration'), children: list(project.scan.coverageConfigurations) },
        { key: 'at', label: t('Last scanned'), children: when(project.lastScannedAt) },
      ]} />
      <Table style={{ marginTop: 16 }} pagination={false} rowKey={(t) => t.framework + t.path} dataSource={project.scan.targets} columns={[
        { title: t('Framework'), dataIndex: 'framework' }, { title: t('Path'), dataIndex: 'path' }, { title: t('Command'), dataIndex: 'command' },
      ]} />
    </>
  )
}
