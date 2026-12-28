import { describe, expect, it } from 'vitest'
import { findDue, fold, parseCommand, type CommandContext } from '@/features/workspace/assistant/assistantActions'
import type { Project, Task } from '@/features/workspace/types'

// Thứ Sáu, 18/12/2026
const today = '2026-12-18'
const task = (key: number, title: string, extra: Partial<Task> = {}) =>
  ({ id: String(key), key, title, projectId: '12', status: 'doing', due: '2026-12-20', assigneeId: null, ...extra }) as Task
const ctx = (over: Partial<CommandContext> = {}): CommandContext => ({
  tasks: [task(9, 'cong viec test'), task(11, '123'), task(157, 'Xây dựng server chat TCP')],
  projects: [{ id: '12', name: 'test public' } as Project, { id: '13', name: 'Đồ án mạng' } as Project],
  me: 'me',
  people: [
    { id: 'me', name: 'NhanAI' },
    { id: 'u-huy', name: 'Huy Nguyễn' },
    { id: 'u-an', name: 'An' },
  ],
  today,
  ...over,
})
const run = (q: string, over?: Partial<CommandContext>) => parseCommand(q, ctx(over))

describe('fold giữ nguyên độ dài để cắt câu gốc', () => {
  it('bỏ dấu, chữ thường, cùng độ dài', () => {
    const s = 'Tạo việc Đặt phòng HỌP'
    expect(fold(s)).toBe('tao viec dat phong hop')
    expect(fold(s).length).toBe(s.length)
  })
})

describe('đọc hạn chót', () => {
  const due = (s: string) => findDue(fold(s), today)?.value
  it.each([
    ['hạn hôm nay', '2026-12-18'],
    ['hạn mai', '2026-12-19'],
    ['ngày mai', '2026-12-19'],
    ['ngày kia', '2026-12-20'],
    ['hạn thứ 6', '2026-12-18'],
    ['trước thứ 2', '2026-12-21'],
    ['thứ hai tuần sau', '2026-12-21'],
    ['chủ nhật tuần sau', '2026-12-27'],
    ['tới hết t7', '2026-12-19'],
    ['hạn là chủ nhật tuần này', '2026-12-20'],
    ['Chủ nhật 27/12', '2026-12-27'],
    ['chủ nhật', '2026-12-20'],
    ['cuối tuần', '2026-12-20'],
    ['3 ngày nữa', '2026-12-21'],
    ['hạn 25/12', '2026-12-25'],
    ['hạn 5/1', '2027-01-05'],
    ['deadline 01/02/2027', '2027-02-01'],
    ['tuần sau', '2026-12-25'],
  ])('%s → %s', (s, want) => expect(due(s)).toBe(want))
  it('ngày không có thật thì bỏ', () => expect(due('hạn 31/2')).toBeUndefined())
  it('"Mai" là tên người không phải ngày mai', () => expect(due('giao cho Mai')).toBeUndefined())
})

describe('tạo việc', () => {
  it('tên, hạn, người nhận, ưu tiên', () => {
    expect(run('tạo việc Viết báo cáo tuần hạn thứ 6 giao cho Huy ưu tiên cao')).toEqual({
      ok: true,
      command: { kind: 'create', title: 'Viết báo cáo tuần', projectId: null, due: '2026-12-18', priority: 'high', assigneeId: 'u-huy' },
    })
  })
  it('mặc định giao cho chính mình, không hạn, ưu tiên trung bình; nhóm được nhắc tên', () => {
    expect(run('thêm việc chuẩn bị slide cho buổi thuyết trình trong nhóm test public')).toEqual({
      ok: true,
      command: { kind: 'create', title: 'chuẩn bị slide cho buổi thuyết trình', projectId: '12', due: '', priority: 'medium', assigneeId: 'me' },
    })
  })
  it('tên trong ngoặc kép', () => {
    const r = run('tạo giúp mình một việc "Họp nhóm, chốt đề tài" hạn mai')
    expect(r).toMatchObject({ ok: true, command: { title: 'Họp nhóm, chốt đề tài', due: '2026-12-19' } })
  })
  it('chỉ có một nhóm thì chọn sẵn nhóm đó', () => {
    const r = run('tạo việc Kiểm thử đăng nhập', { projects: [{ id: '12', name: 'test public' } as Project] })
    expect(r).toMatchObject({ ok: true, command: { projectId: '12' } })
  })
  it('"giao việc … cho An" là tạo việc mới giao cho An', () => {
    expect(run('giao việc dọn dữ liệu mẫu cho An hạn 3 ngày nữa')).toMatchObject({
      ok: true, command: { kind: 'create', title: 'dọn dữ liệu mẫu', assigneeId: 'u-an', due: '2026-12-21' },
    })
  })
  it('thiếu tên việc thì hỏi lại (và nhờ AI tách thử)', () => {
    expect(run('tạo việc mới hạn mai')).toMatchObject({ ok: false, needsTitle: true })
  })
})

describe('sửa việc', () => {
  it('đổi hạn', () => {
    expect(run('đổi hạn TF-9 sang thứ 2')).toEqual({ ok: true, command: { kind: 'update', taskId: '9', changes: { due: '2026-12-21' } } })
  })
  it('gia hạn thêm N ngày tính từ hạn cũ', () => {
    expect(run('gia hạn TF-9 thêm 2 ngày')).toMatchObject({ ok: true, command: { changes: { due: '2026-12-22' } } })
  })
  it('giao việc có sẵn cho người khác', () => {
    expect(run('giao TF-11 cho Huy')).toEqual({ ok: true, command: { kind: 'update', taskId: '11', changes: { assigneeId: 'u-huy' } } })
    expect(run('giao việc TF-11 cho Huy')).toMatchObject({ ok: true, command: { kind: 'update', changes: { assigneeId: 'u-huy' } } })
  })
  it('đánh dấu xong / đổi trạng thái', () => {
    expect(run('đánh dấu TF-9 xong')).toMatchObject({ ok: true, command: { changes: { status: 'done' } } })
    expect(run('chuyển TF-9 sang chờ duyệt')).toMatchObject({ ok: true, command: { changes: { status: 'review' } } })
  })
  it('đổi tên', () => {
    expect(run('đổi tên TF-11 thành "Thiết kế CSDL"')).toEqual({
      ok: true, command: { kind: 'update', taskId: '11', changes: { title: 'Thiết kế CSDL' } },
    })
  })
  it('mã không có thì báo', () => {
    expect(run('đổi hạn TF-999 sang mai')).toMatchObject({ ok: false })
  })
  it('không nói đổi gì thì hỏi lại', () => {
    expect(run('sửa TF-9')).toMatchObject({ ok: false })
  })
})

describe('xoá việc', () => {
  it('theo mã, nhiều mã', () => {
    expect(run('xoá TF-9')).toEqual({ ok: true, command: { kind: 'delete', taskIds: ['9'] } })
    expect(run('xóa việc TF-9 và TF-11')).toEqual({ ok: true, command: { kind: 'delete', taskIds: ['9', '11'] } })
  })
  it('theo tên việc', () => {
    expect(run('xoá việc xây dựng server chat tcp')).toEqual({ ok: true, command: { kind: 'delete', taskIds: ['157'] } })
  })
  it('không rõ việc nào thì hỏi lại', () => {
    expect(run('xoá việc đó đi')).toMatchObject({ ok: false })
  })
})

describe('không phải câu lệnh', () => {
  it.each([
    'TF-9 xong chưa?',
    'việc nào sắp đến hạn?',
    'tạo việc thế nào?',
    'làm sao để xoá việc',
    'lên kế hoạch tuần này giúp tôi',
    'Huy đang làm gì',
    'tóm tắt tiến độ',
    'xoá lịch sử chat',
  ])('%s', (q) => expect(run(q)).toBeNull())
})

describe('chữ "xoá / gỡ bỏ" trong tên việc không phải lệnh xoá', () => {
  const c = ctx({ tasks: [task(9, 'cong viec test'), task(39, 'gỡ bỏ tính năng thừa')], today })
  const kind = (q: string) => {
    const r = parseCommand(q, c)
    return r?.ok ? r.command.kind : null
  }
  it.each([
    ['việc gỡ bỏ tính năng thừa giao lại cho ducne làm luôn nhé', null],
    ['tạo việc gỡ bỏ tính năng thừa ở trang chủ', 'create'],
    ['đổi tên TF-9 thành xoá file rác', 'update'],
    ['đổi hạn TF-39 gỡ bỏ tính năng thừa sang 25/12', 'update'],
    ['xoá việc gỡ bỏ tính năng thừa', 'delete'],
    ['gỡ bỏ TF-9', 'delete'],
  ])('%s → %s', (q, want) => expect(kind(q)).toBe(want))

  it.each(['dời hạn cái việc kia đi', 'xoá mấy việc kia'])('không rõ việc nào thì hỏi lại ngay: %s', (q) =>
    expect(parseCommand(q, c)).toMatchObject({ ok: false }))
  it('"ngày kia" không phải "việc kia"', () => expect(kind('tạo việc in tài liệu hạn ngày kia')).toBe('create'))
})
