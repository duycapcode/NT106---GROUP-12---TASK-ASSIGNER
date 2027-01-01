import { beforeEach, describe, expect, it, vi } from 'vitest'

// Sửa và xoá việc qua khung chat. Hôm nay: thứ Hai 28/12/2026
vi.useFakeTimers({ now: new Date('2026-12-28T03:00:00Z'), toFake: ['Date'] })
const h = vi.hoisted(() => ({ update: vi.fn(), remove: vi.fn(), stream: vi.fn(), command: vi.fn(), tasks: [] as any[], projects: [] as any[] }))
vi.mock('@/features/workspace/tasks/taskStore', () => ({
  useTasks: () => ({
    tasks: { value: h.tasks }, projects: h.projects, meId: { value: 'me' }, remoteTasks: { value: true },
    taskById: (id: string) => h.tasks.find((t) => t.id === id), updateTaskRemote: h.update, deleteTasksRemote: h.remove,
  }),
}))
vi.mock('@/features/workspace/composables/useProfile', () => ({
  useProfile: () => ({ user: { value: { id: 'me' } }, profile: { value: { displayName: 'testAI' } }, firstName: { value: 'testAI' } }),
}))
vi.mock('@/features/workspace/groups/useGroups', () => ({
  useGroups: () => ({
    group: () => undefined, person: (id: string) => ({ name: id === 'me' ? 'testAI' : 'Huy' }), displayName: (_g: string, id: string) => (id === 'me' ? 'testAI' : 'Huy'),
    groups: { value: [{ id: '12', name: 'test public', members: [{ userId: 'me' }, { userId: 'huy' }] }] },
  }),
}))
vi.mock('@/features/workspace/assistant/assistantService', async (orig) => ({
  ...(await orig<object>()), streamChat: h.stream, runAiCommand: h.command, warmUp: vi.fn(),
}))
import { __resetAssistant, useAssistant } from '@/features/workspace/assistant/useAssistant'
import { pickChoice, saysYesDelete } from '@/features/workspace/assistant/assistantDialog'

const task = (key: number, title: string, due: string, extra: object = {}) =>
  ({ id: String(key), key, title, due, projectId: '12', status: 'todo', priority: 'medium', assigneeId: 'me', reviewerId: null, subtasks: [], ...extra })
let a: ReturnType<typeof useAssistant>
const last = () => a.messages.value[a.messages.value.length - 1]
const cards = () => a.messages.value.filter((m) => m.action && m.action.state === 'pending').map((m) => m.action!.command)
const fresh = () => { sessionStorage.clear(); __resetAssistant(); a = useAssistant() }
const none = { command: null, reply: null, tool: null, notCommand: true, note: null }

beforeEach(() => {
  sessionStorage.clear(); __resetAssistant(); vi.clearAllMocks()
  h.projects.splice(0, 9, { id: '12', name: 'test public' })
  h.tasks.splice(0, 99, task(1, 'Fix lỗi', '2026-12-24'), task(3, 'Sửa lỗi', '2026-12-27'), task(4, 'ôn thi', '2026-12-27'),
    task(5, 'ôn thi', '2026-12-30', { assigneeId: 'huy' }), task(6, 'Viết báo cáo', '2026-12-30', { time: '09:00' }), task(8, 'Mua nước', '', { assigneeId: null }))
  h.command.mockResolvedValue(none)
  h.stream.mockImplementation(async (i: any) => i.onChunk('chữ của AI'))
  h.update.mockImplementation(async (id: string) => ({ ok: true, value: h.tasks.find((t) => t.id === id) }))
  h.remove.mockResolvedValue({ ok: true, value: 1 })
  a = useAssistant()
})

describe('bỏ một phần của việc không phải là xoá việc', () => {
  it.each([
    ['bỏ hạn viết báo cáo', { due: '' }],
    ['xóa hạn của viết báo cáo đi', { due: '' }],
    ['bỏ người làm của viết báo cáo', { assigneeId: null }],
    ['xóa hạn với người làm của viết báo cáo', { due: '', assigneeId: null }],
  ])('%s', async (q, changes) => {
    await a.askAi(q)
    expect(cards()).toEqual([{ kind: 'update', taskId: '6', changes }])
    expect(h.command).not.toHaveBeenCalled()
  })
  it('bỏ hạn thì bỏ luôn giờ, và nói rõ trên thẻ', async () => {
    await a.askAi('bỏ hạn viết báo cáo')
    expect(last().text).toBe('Sửa "Viết báo cáo": bỏ hạn.')
    await a.askAi('ok')
    expect(h.update).toHaveBeenCalledWith('6', { due: '', time: '' })
  })
  it.each(['xóa chữ báo cáo trong tên việc viết báo cáo', 'xoá mô tả việc viết báo cáo', 'xóa bình luận của viết báo cáo'])(
    '"%s" để AI đọc, không ra thẻ xoá việc', async (q) => {
      await a.askAi(q)
      expect(cards()).toEqual([])
      expect(h.command).toHaveBeenCalled()
    })
  it('chưa có gì để bỏ thì nói vậy', async () => {
    await a.askAi('bỏ hạn mua nước')
    expect(last().text).toContain('vốn chưa đặt hạn')
    expect(cards()).toEqual([])
  })
})

describe('việc trùng tên: chọn ngay trong khung chat', () => {
  it('xoá: đánh số, chọn "2" thì chỉ xoá đúng việc đó', async () => {
    await a.askAi('xóa việc ôn thi')
    expect(last().text).toContain('1. "ôn thi": cần làm, hạn 27/12/2026, giao cho bạn')
    expect(last().text).toContain('2. "ôn thi": cần làm, hạn 30/12/2026, giao cho Huy')
    await a.askAi('số 2')
    expect(cards()).toEqual([{ kind: 'delete', taskIds: ['5'] }])
    expect(h.remove).not.toHaveBeenCalled()
  })
  it('sửa: giữ yêu cầu ban đầu', async () => {
    await a.askAi('đổi hạn việc ôn thi sang thứ 7')
    await a.askAi('cái thứ nhất')
    expect(cards()).toEqual([{ kind: 'update', taskId: '4', changes: { due: '2027-01-02' } }])
  })
  it('"cả hai" gom vào một thẻ xoá; "thôi" thì dừng', async () => {
    await a.askAi('xóa việc ôn thi')
    await a.askAi('cả hai')
    expect(cards()).toEqual([{ kind: 'delete', taskIds: ['4', '5'] }])
    fresh()
    await a.askAi('xóa việc ôn thi')
    await a.askAi('thôi')
    expect(last().text).toContain('Đã huỷ')
    expect(cards()).toEqual([])
  })
  it('xoá "ôn thi và sửa lỗi" không tự gom cả hai việc ôn thi', async () => {
    await a.askAi('xóa ôn thi và sửa lỗi')
    expect(cards()).toEqual([])
    await a.askAi('1')
    expect(cards()).toEqual([{ kind: 'delete', taskIds: ['3', '4'] }])
  })
  it('AI báo trùng tên thì cũng cho chọn', async () => {
    h.command.mockResolvedValue({ ...none, notCommand: false, reply: 'Có 2 việc giống "ôn thi"' })
    await a.askAi('dời cái ôn thi lại một chút giúp mình')
    expect(last().choose?.ids).toEqual(['4', '5'])
    await a.askAi('2')
    expect(h.command.mock.calls.at(-1)![0]).toContain('(TF-5)')
  })
  it('hai việc giống hệt nhau: ghi việc nào tạo trước', async () => {
    Object.assign(h.tasks.find((t) => t.id === '5'), { due: '2026-12-27', assigneeId: 'me' })
    await a.askAi('xóa việc ôn thi')
    expect(last().text).toMatch(/1\. .*tạo trước\n2\. .*tạo sau/)
  })
  it('đọc các kiểu chọn', () => {
    expect(['1', 'số 2', 'cái thứ hai', 'cái cuối', 'cả hai', 'việc 1 nhé'].map((t) => pickChoice(t, 2))).toEqual([[0], [1], [1], [1], [0, 1], [0]])
    expect(['3', 'thứ 7', 'hôm nay có gì', 'tạo việc 2'].map((t) => pickChoice(t, 2))).toEqual([null, null, null, null])
  })
})

describe('đổi tên kèm yêu cầu khác', () => {
  it.each([
    ['sửa tên viết báo cáo thành Báo cáo cuối kỳ và giao cho Huy', { title: 'Báo cáo cuối kỳ', assigneeId: 'huy' }],
    ['đổi tên viết báo cáo thành Báo cáo cuối kỳ, hạn thứ 7', { title: 'Báo cáo cuối kỳ', due: '2027-01-02' }],
    ['đổi tên viết báo cáo thành Mua bánh và nước', { title: 'Mua bánh và nước' }],
    ['đổi tên viết báo cáo thành "Họp và giao cho Huy"', { title: 'Họp và giao cho Huy' }],
  ])('%s', async (q, changes) => {
    await a.askAi(q)
    expect(cards()).toEqual([{ kind: 'update', taskId: '6', changes }])
  })
})

describe('xoá', () => {
  it('"có", "ừ", "xoá đi" không tự xoá, nhắc bấm nút, thẻ vẫn còn', async () => {
    await a.askAi('xóa việc viết báo cáo')
    for (const yes of ['có', 'ừ', 'xoá đi', 'ok']) {
      await a.askAi(yes)
      expect(last().text).toContain('bấm nút Xoá')
    }
    expect(cards()).toEqual([{ kind: 'delete', taskIds: ['6'] }])
    expect(h.remove).not.toHaveBeenCalled()
    expect(h.command).not.toHaveBeenCalled()
    expect(saysYesDelete('có việc gì không')).toBe(false)
  })
  it('vừa sửa vừa xoá: "ok" chạy thẻ sửa, thẻ xoá vẫn chờ bấm nút', async () => {
    h.command.mockResolvedValue({ ...none, notCommand: false, command: { kind: 'update', taskId: '3', changes: { assigneeId: 'huy' } },
      more: [{ command: { kind: 'delete', taskIds: ['1'] }, reply: null, note: null }] })
    await a.askAi('giao sửa lỗi cho Huy rồi xóa việc fix lỗi')
    await a.askAi('ok')
    expect(h.update).toHaveBeenCalledWith('3', { assigneeId: 'huy' })
    expect(h.remove).not.toHaveBeenCalled()
    expect(cards()).toEqual([{ kind: 'delete', taskIds: ['1'] }])
  })
  it('hoàn tác: nói thật là chưa làm được', async () => {
    for (const q of ['hoàn tác', 'khôi phục việc vừa xóa']) {
      await a.askAi(q)
      expect(last().text).toContain('chưa hoàn tác được')
    }
  })
  it('bấm nút thì xoá đúng một việc', async () => {
    await a.askAi('xóa việc viết báo cáo')
    await a.confirmAction(last().id, cards()[0])
    expect(h.remove.mock.calls).toEqual([[['6']]])
    expect(last().text).toBe('Đã xoá 1 công việc.')
  })
  it('nói một phần tên, tên không có, xoá hàng loạt', async () => {
    await a.askAi('xóa việc báo cáo đi')
    expect(cards()).toEqual([{ kind: 'delete', taskIds: ['6'] }])
    fresh()
    await a.askAi('xóa việc nấu cơm giúp mình')
    expect(last().text).toContain('không tìm thấy việc nào tên "nấu cơm"')
    for (const q of ['xóa hết việc quá hạn', 'xóa tất cả công việc']) {
      await a.askAi(q)
      expect(last().text).toContain('không xoá hàng loạt')
    }
    expect(cards()).toEqual([])
  })
  it('việc con đã bị người khác xoá: không báo "đã xong"', async () => {
    h.command.mockResolvedValue({ ...none, notCommand: false, command: { kind: 'subtask-update', taskId: '6', subtaskIds: ['99'], done: true } })
    await a.askAi('đánh dấu xong việc con viết chương 1')
    await a.askAi('ok')
    expect(a.messages.value.some((m) => m.text.startsWith('Đã đánh dấu'))).toBe(false)
  })
})
