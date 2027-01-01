import { PlusOutlined } from '@ant-design/icons'
import { Button, Form, Input, Modal, Popconfirm, Space, Table, Tag } from 'antd'
import { useState } from 'react'
import { Link, useNavigate } from 'react-router-dom'
import { Loadable, Page, useAction } from '../components/common'
import { useApi } from '../hooks/useApi'
import { api } from '../services/api'
import type { Project } from '../types'
import { t } from '../i18n'

export function ProjectsPage() {
  const { data, error, loading, reload } = useApi<Project[]>('/projects')
  const [adding, setAdding] = useState(false)
  const [busy, setBusy] = useState(false)
  const [form] = Form.useForm<{ path: string; name?: string }>()
  const act = useAction()
  const navigate = useNavigate()

  const add = async (values: { path: string; name?: string }) => {
    setBusy(true)
    await act(async () => {
      const project = await api.post<Project>('/projects', values)
      setAdding(false)
      form.resetFields()
      navigate(`/projects/${project.id}`)
    }, t('Project registered'))
    setBusy(false)
  }

  return (
    <Page title={t('Projects')} extra={<Button type="primary" icon={<PlusOutlined />} onClick={() => setAdding(true)}>{t('Add project')}</Button>}>
      <Loadable loading={loading} error={error}>
        {() => (
          <Table rowKey="id" dataSource={data} scroll={{ x: true }} columns={[
            { title: t('Name'), render: (_, p) => <Link to={`/projects/${p.id}`}>{p.name}</Link> },
            { title: t('Root'), dataIndex: 'rootPath' },
            { title: t('Languages'), render: (_, p) => p.scan.languages.map((l) => <Tag key={l}>{l}</Tag>) },
            { title: t('Frameworks'), render: (_, p) => [...new Set(p.scan.targets.map((t) => t.framework))].map((f) => <Tag color="blue" key={f}>{f}</Tag>) },
            {
              title: t('Actions'), render: (_, p) => (
                <Space>
                  <Button size="small" onClick={() => act(async () => { await api.post(`/projects/${p.id}/scan`); reload() }, t('Rescanned'))}>{t('Rescan')}</Button>
                  <Popconfirm title={t('Remove this registration?')} description={t('History is deleted. Source files are not touched.')}
                    onConfirm={() => act(async () => { await api.delete(`/projects/${p.id}`); reload() }, t('Removed'))}>
                    <Button size="small" danger>{t('Remove')}</Button>
                  </Popconfirm>
                </Space>
              ),
            },
          ]} />
        )}
      </Loadable>
      <Modal title={t('Add project')} open={adding} onCancel={() => setAdding(false)} onOk={() => form.submit()} confirmLoading={busy} okText={t('Register')}>
        <Form form={form} layout="vertical" onFinish={add}>
          <Form.Item name="path" label={t('Project directory')} rules={[{ required: true }]} extra={t('Full path of a local folder. It is only read; nothing is executed.')}>
            <Input placeholder="C:\code\my-project" />
          </Form.Item>
          <Form.Item name="name" label={t('Name (optional)')}><Input /></Form.Item>
        </Form>
      </Modal>
    </Page>
  )
}
