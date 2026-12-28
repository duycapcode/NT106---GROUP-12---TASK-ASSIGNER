import { describe, expect, it } from 'vitest'
import { withoutCodes } from '@/features/workspace/tasks/taskNames'
import { segment } from '@/features/workspace/assistant/assistantBrain'
import { parseCommand, type CommandContext } from '@/features/workspace/assistant/assistantActions'

const names: Record<number, string> = { 32: 'Viết báo cáo', 35: 'Làm slide báo cáo', 38: 'Fix lỗi' }
const titleOf = (k: number) => names[k]

describe('bỏ mã TF-… khỏi chữ hiện ra', () => {
  it.each([
    ['Nhóm đang có việc liên quan: TF-32 «Viết báo cáo» (An, hạn 03/01), TF-35 «Làm slide báo cáo».', 'Nhóm đang có việc liên quan: «Viết báo cáo» (An, hạn 03/01), «Làm slide báo cáo».'],
    ['- TF-38 Fix lỗi (hạn 24/12) – An', '- Fix lỗi (hạn 24/12) – An'],
    ['- TF-38 «Tên cũ» · An', '- «Tên cũ» · An'],
    ['Nên bắt đầu với TF-38 (còn 1 ngày).', 'Nên bắt đầu với «Fix lỗi» (còn 1 ngày).'],
    ['Sắp đến hạn · TF-38', 'Sắp đến hạn'],
    ['TF-38 · Fix lỗi', 'Fix lỗi'],
    ['Bình luận mới ở TF-999', 'Bình luận mới ở một công việc'],
    ['Không có mã nào', 'Không có mã nào'],
  ])('%s', (a, b) => expect(withoutCodes(a, titleOf)).toBe(b))
  it('nút việc trong câu trả lời của trợ lý hiện tên, không lặp tên', () => {
    expect(segment('Làm TF-38 "Fix lỗi" trước', (c) => titleOf(Number(c.slice(3))) ?? false)).toEqual([
      { kind: 'text', text: 'Làm ' }, { kind: 'task', code: 'TF-38', title: 'Fix lỗi' }, { kind: 'text', text: ' trước' },
    ])
  })
})

describe('ra lệnh bằng tên việc', () => {
  const t = (key: number, title: string, due = '2026-12-24') => ({ id: String(key), key, title, due, projectId: '1', status: 'todo' })
  const ctx = (tasks: unknown[]) => ({ tasks, projects: [], me: 'me', people: [{ id: 'h', name: 'Huy' }], today: '2026-12-23' }) as unknown as CommandContext
  const some = ctx([t(1, 'Sửa lỗi'), t(2, 'Sửa lỗi chat'), t(3, '123'), t(4, 'Viết báo cáo')])
  it.each([
    ['đổi hạn việc Viết báo cáo sang thứ 6', { kind: 'update', taskId: '4', changes: { due: '2026-12-25' } }],
    ['giao Viết báo cáo cho Huy', { kind: 'update', taskId: '4', changes: { assigneeId: 'h' } }],
    ['đánh dấu "Viết báo cáo" xong', { kind: 'update', taskId: '4', changes: { status: 'done' } }],
    ['xoá việc sửa lỗi chat', { kind: 'delete', taskIds: ['2'] }],
    ['xoá việc sửa lỗi', { kind: 'delete', taskIds: ['1'] }],
    ['xoá việc 123', { kind: 'delete', taskIds: ['3'] }],
  ])('%s', (q, command) => expect(parseCommand(q, some)).toMatchObject({ ok: true, command }))
  it('trùng tên thì không đoán', () => {
    const r = parseCommand('xoá việc sửa lỗi', ctx([t(1, 'Sửa lỗi'), t(2, 'Sửa lỗi', '2026-12-27')]))
    expect(r).toMatchObject({ ok: false, reply: expect.stringMatching(/1\..*24\/12\/2026[^]*2\..*27\/12\/2026/), choose: expect.any(Array) })
  })
})
