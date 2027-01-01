import { BugOutlined, DashboardOutlined, FolderOpenOutlined, HistoryOutlined, PieChartOutlined, SettingOutlined, BranchesOutlined, CloudUploadOutlined } from '@ant-design/icons'
import { Layout, Menu } from 'antd'
import { Link, Route, Routes, useLocation } from 'react-router-dom'
import { CoveragePage } from '../pages/CoveragePage'
import { DeploymentsPage } from '../pages/DeploymentsPage'
import { DesignerPage } from '../pages/DesignerPage'
import { PipelineRunPage } from '../pages/PipelineRunPage'
import { PipelinesPage } from '../pages/PipelinesPage'
import { ExecutionPage } from '../pages/ExecutionPage'
import { FailuresPage } from '../pages/FailuresPage'
import { HistoryPage } from '../pages/HistoryPage'
import { OverviewPage } from '../pages/OverviewPage'
import { ProjectPage } from '../pages/ProjectPage'
import { ProjectsPage } from '../pages/ProjectsPage'
import { SettingsPage } from '../pages/SettingsPage'
import { t } from '../i18n'
import { LanguageSwitch } from '../components/LanguageSwitch'

const nav = [
  { key: '/', icon: <DashboardOutlined />, label: 'Overview' },
  { key: '/projects', icon: <FolderOpenOutlined />, label: 'Projects' },
  { key: '/history', icon: <HistoryOutlined />, label: 'Executions' },
  { key: '/pipelines', icon: <BranchesOutlined />, label: 'Pipelines' },
  { key: '/deployments', icon: <CloudUploadOutlined />, label: 'Deployments' },
  { key: '/coverage', icon: <PieChartOutlined />, label: 'Coverage' },
  { key: '/failures', icon: <BugOutlined />, label: 'Failures' },
  { key: '/settings', icon: <SettingOutlined />, label: 'Settings' },
]

export function AppLayout() {
  const path = '/' + (useLocation().pathname.split('/')[1] ?? '')
  const selected = path === '/executions' ? '/history' : path === '/pipeline-runs' ? '/pipelines' : path
  return (
    <Layout style={{ minHeight: '100vh' }}>
      <Layout.Sider breakpoint="lg" collapsedWidth={56}>
        <div style={{ color: '#fff', fontWeight: 600, fontSize: 18, padding: 16, whiteSpace: 'nowrap', overflow: 'hidden' }}>TestForge</div>
        <div style={{ padding: '0 8px 12px' }}><LanguageSwitch /></div>
        <Menu theme="dark" selectedKeys={[selected]} items={nav.map((n) => ({ ...n, label: <Link to={n.key}>{t(n.label)}</Link> }))} />
      </Layout.Sider>
      <Layout.Content style={{ padding: 24, minWidth: 0 }}>
        <Routes>
          <Route path="/" element={<OverviewPage />} />
          <Route path="/projects" element={<ProjectsPage />} />
          <Route path="/projects/:id" element={<ProjectPage />} />
          <Route path="/history" element={<HistoryPage />} />
          <Route path="/executions/:id" element={<ExecutionPage />} />
          <Route path="/pipelines" element={<PipelinesPage />} />
          <Route path="/pipelines/new" element={<DesignerPage />} />
          <Route path="/pipelines/:id/edit" element={<DesignerPage />} />
          <Route path="/pipeline-runs/:id" element={<PipelineRunPage />} />
          <Route path="/deployments" element={<DeploymentsPage />} />
          <Route path="/coverage" element={<CoveragePage />} />
          <Route path="/failures" element={<FailuresPage />} />
          <Route path="/settings" element={<SettingsPage />} />
          <Route path="*" element={<OverviewPage />} />
        </Routes>
      </Layout.Content>
    </Layout>
  )
}
