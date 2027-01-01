import { describe, expect, it } from 'vitest'
import { looksLikeCommand, toTaskCommand } from '@/features/workspace/assistant/assistantActions'

describe('looksLikeCommand: câu nào gửi cho AI chọn công cụ', () => {
  it.each([
    'dời cái báo cáo sang thứ 6 nhé',
    'phân công việc thiết kế CSDL cho An',
    'giao TF-9 cho Huy',
    'tạo việc chuẩn bị slide demo',
    'đánh dấu việc viết báo cáo là xong',
    'xoá mấy việc test hôm qua đi',
  ])('lệnh: %s', (q) => expect(looksLikeCommand(q)).toBe(true))

  it.each([
    'TF-9 tới hạn chưa?',
    'làm sao để tạo việc?',
    'hôm nay mình có việc gì',
    'chào bạn',
    'tóm tắt tiến độ nhóm',
    '',
  ])('không phải lệnh: %s', (q) => expect(looksLikeCommand(q)).toBe(false))
})

describe('toTaskCommand: kiểm khuôn lệnh máy chủ trả về', () => {
  it('nhận lệnh tạo hợp lệ', () => {
    expect(toTaskCommand({ kind: 'create', title: ' Slide ', projectId: '12', due: '2026-12-25', priority: 'high', assigneeId: 'u1' }))
      .toEqual({ kind: 'create', title: 'Slide', projectId: '12', due: '2026-12-25', priority: 'high', assigneeId: 'u1' })
  })

  it('bỏ trường lạ, giữ bỏ giao (null)', () => {
    expect(toTaskCommand({ kind: 'update', taskId: '9', changes: { status: 'done', assigneeId: null, hack: 1, priority: 'urgent' } }))
      .toEqual({ kind: 'update', taskId: '9', changes: { status: 'done', assigneeId: null } })
  })

  it.each([
    null,
    { kind: 'create', title: '' },
    { kind: 'create', title: 'A', due: '25/12' },
    { kind: 'update', taskId: '9', changes: {} },
    { kind: 'update', taskId: 9, changes: { status: 'done' } },
    { kind: 'delete', taskIds: [] },
    { kind: 'drop_table' },
  ])('từ chối lệnh hỏng: %j', (raw) => expect(toTaskCommand(raw)).toBeNull())
})
