import { beforeEach, describe, expect, it, vi } from 'vitest'

// Đoạn chat thật bị trả lời sai, ngày 23/12/2026 (thứ Tư)
vi.useFakeTimers({ now: new Date('2026-12-23T03:00:00Z'), toFake: ['Date'] })
const h = vi.hoisted(() => ({ submit: vi.fn(), update: vi.fn(), stream: vi.fn(), command: vi.fn(), tasks: [] as any[], projects: [] as any[] }))
vi.mock('@/features/workspace/tasks/taskStore', () => ({
  useTasks: () => ({
    tasks: { value: h.tasks }, projects: h.projects, meId: { value: 'me' }, remoteTasks: { value: true },
    taskById: (id: string) => h.tasks.find((t) => t.id === id), taskCode: (t: any) => `TF-${t.key}`,
    submitTask: h.submit, updateTaskRemote: h.update, deleteTasksRemote: vi.fn(),
  }),
}))
vi.mock('@/features/workspace/composables/useProfile', () => ({
  useProfile: () => ({ user: { value: { id: 'me' } }, profile: { value: { displayName: 'testAI' } }, firstName: { value: 'testAI' } }),
}))
vi.mock('@/features/workspace/groups/useGroups', () => ({
  useGroups: () => ({
    person: (id: string) => ({ name: id === 'me' ? 'testAI' : 'Huy Nguyễn' }),
    displayName: (_g: string, id: string) => (id === 'me' ? 'NhanAI' : 'Huy Nguyễn'),
    groups: { value: [{ id: '12', members: [{ userId: 'me' }, { userId: 'huy' }] }] },
  }),
}))
vi.mock('@/features/workspace/assistant/assistantService', async (orig) => ({
  ...(await orig<object>()), streamChat: h.stream, runAiCommand: h.command, warmUp: vi.fn(),
}))
import { __resetAssistant, useAssistant } from '@/features/workspace/assistant/useAssistant'

const task = (key: number, title: string, due: string, projectId = '12') =>
  ({ id: String(key), key, title, due, projectId, status: 'todo', priority: 'medium', assigneeId: 'me', reviewerId: null, subtasks: [] })
let a: ReturnType<typeof useAssistant>
const last = () => a.messages.value[a.messages.value.length - 1]
const card = () => [...a.messages.value].reverse().find((m) => m.action)!.action!

beforeEach(() => {
  sessionStorage.clear(); __resetAssistant(); vi.clearAllMocks()
  h.tasks.splice(0, 9, task(38, 'Fix lỗi', '2026-12-24'), task(39, 'gỡ bỏ tính năng thừa', '2026-12-24'), task(30, 'Sửa lỗi', '2026-12-27'))
  h.projects.splice(0, 9, { id: '7', name: 'CLB' }, { id: '12', name: 'test public' })
  h.submit.mockImplementation(async (x: any) => ({ ok: true, value: { key: 41, title: x.title } }))
  h.command.mockResolvedValue({ command: null, reply: 'Bạn muốn tạo việc tên là gì?', tool: null, notCommand: false, note: null })
  h.stream.mockImplementation(async (i: any) => i.onChunk('chữ của AI'))
  a = useAssistant()
})

describe('một câu nhờ nhiều việc', () => {
  const two = { command: { kind: 'create', title: 'Mua nước', projectId: '12', due: '2026-12-24', priority: 'medium', assigneeId: 'me' }, reply: null, tool: null, notCommand: false, note: null,
    more: [{ command: { kind: 'create', title: 'In poster', projectId: '12', due: '2026-12-24', priority: 'medium', assigneeId: 'me' }, reply: null, note: null }] }
  it('hiện đủ hai thẻ, "tạo đi" tạo cả hai, "thôi" huỷ cả hai', async () => {
    h.command.mockResolvedValue(two)
    await a.askAi('tạo việc mua nước và việc in poster, hạn mai')
    expect(a.messages.value.filter((m) => m.action).length).toBe(2)
    await a.askAi('tạo đi')
    expect(h.submit.mock.calls.map((c) => c[0].title)).toEqual(['Mua nước', 'In poster'])
    await a.askAi('tạo việc mua nước và việc in poster, hạn mai')
    await a.askAi('thôi')
    expect(a.messages.value.filter((m) => m.action?.state === 'pending')).toEqual([])
    expect(h.submit).toHaveBeenCalledTimes(2)
  })
  it('phần chưa rõ thì hỏi lại sau thẻ', async () => {
    h.command.mockResolvedValue({ ...two, more: [{ command: null, reply: 'Giao cho ai?', note: null }] })
    await a.askAi('tạo việc mua nước rồi giao TF-38')
    expect(last().text).toBe('Giao cho ai?')
  })
})

describe('đoạn chat bị trả lời tệ', () => {
  it('câu tự do "tuần này có lịch ôn thi tới hết t7" → tên gọn, hạn thứ 7, chọn sẵn nhóm', async () => {
    await a.askAi('tạo việc tuần này có lịch ôn thi tới hết t7')
    expect(card().command).toMatchObject({ kind: 'create', title: 'Ôn thi', due: '2026-12-26', projectId: '12', assigneeId: 'me' })
  })
  it('"tự tạo đi" là đồng ý với thẻ đang chờ', async () => {
    await a.askAi('tạo việc tuần này có lịch ôn thi tới hết t7')
    await a.askAi('tự tạo đi')
    expect(h.submit).toHaveBeenCalledTimes(1)
    expect(last().text).toContain('Đã tạo việc')
    expect(h.stream).not.toHaveBeenCalled()
    await a.askAi('tạo đi')
    expect(h.submit).toHaveBeenCalledTimes(1)
  })
  it.each(['"tạo việc Ôn thi tuần này, hạn Chủ nhật 27/12, giao cho testA', '"tạo việc Ôn thi tuần này, hạn Chủ nhật 27/12, giao cho testAI',
    '"tạo việc Ôn thi tuần này, hạn Chủ nhật 27/12', 'tạo việc Ôn thi, hạn CN, giao cho NhanAI'])('%s', async (q) => {
    await a.askAi(q)
    expect(card().command).toMatchObject({ title: 'Ôn thi', due: '2026-12-27', assigneeId: 'me' })
    expect(h.command).not.toHaveBeenCalled()
  })
  it('"thêm lịch ôn thi chưa" nói đúng tình trạng, không hỏi AI', async () => {
    await a.askAi('tạo việc ôn thi hạn t7')
    await a.askAi('thêm lịch ôn thi chưa')
    expect(last().text).toMatch(/^Chưa/)
    await a.askAi('tạo đi')
    await a.askAi('thêm lịch ôn thi chưa?')
    expect(last().text).toMatch(/^Rồi/)
    expect(h.stream).not.toHaveBeenCalled()
  })
  it('chưa có thẻ nào mà hỏi "thêm lịch ôn thi chưa" → nói chưa, kèm thẻ để tạo', async () => {
    await a.askAi('thêm lịch ôn thi chưa')
    expect(last().text).toMatch(/^Chưa có/)
    expect(card().command).toMatchObject({ title: 'Ôn thi' })
    __resetAssistant(); a = useAssistant()
    await a.askAi('tạo việc sửa lỗi chưa')
    expect(last().text).toMatch(/^Rồi/)
    expect(last().tasks!.map((t) => t.code)).toEqual(['TF-30'])
  })
  it('"hạn là chủ nhật tuần này" sửa thẻ đang chờ, không liệt kê việc', async () => {
    await a.askAi('tạo việc ôn thi')
    await a.askAi('hạn là chủ nhật tuần này')
    expect(card()).toMatchObject({ state: 'pending', command: { title: 'ôn thi', due: '2026-12-27' } })
    expect(a.messages.value.filter((m) => m.action?.state === 'pending')).toHaveLength(1)
    await a.askAi('giao cho Huy')
    await a.askAi('ưu tiên cao')
    expect(card().command).toMatchObject({ due: '2026-12-27', assigneeId: 'huy', priority: 'high' })
  })
})

describe('nhiều thẻ', () => {
  it('nhắn lại cùng việc thì chỉ còn một thẻ; "thôi" rồi "tạo đi" không chạy thẻ cũ', async () => {
    await a.askAi('tạo việc nộp bài')
    await a.askAi('tạo việc ôn thi hạn t7')
    await a.askAi('tạo việc ôn thi hạn CN')
    expect(a.messages.value.filter((m) => m.action?.state === 'pending')).toHaveLength(2)
    await a.askAi('thôi')
    await a.askAi('tạo đi')
    expect(h.submit).not.toHaveBeenCalled()
  })
})

describe('không hiểu nhầm', () => {
  beforeEach(() => a.askAi('tạo việc ôn thi hạn t7'))
  it.each(['đừng tạo', 'khoan', 'thôi', 'không', 'tôi tự làm', 'tạo đi được không?', 'tuần này có việc gì', 'việc nào hạn chủ nhật'])('không tạo khi nhắn: %s', async (q) => {
    await a.askAi(q)
    expect(h.submit).not.toHaveBeenCalled()
    expect(card().command).toMatchObject({ due: '2026-12-26' })
  })
  it('"thôi" thì huỷ thẻ', async () => {
    await a.askAi('thôi')
    expect(card().state).toBe('cancelled')
  })
  it('"ok" sau một câu trả lời khác không tạo việc', async () => {
    await a.askAi('tuần này có việc gì')
    await a.askAi('ok')
    expect(h.submit).not.toHaveBeenCalled()
  })
  it('xoá thì vẫn phải bấm nút', async () => {
    await a.askAi('xoá TF-38')
    await a.askAi('ok')
    expect(card()).toMatchObject({ state: 'pending', command: { kind: 'delete' } })
    expect(last().text).toContain('Xoá')
  })
})

describe('hỏi lại rồi nhớ câu trả lời', () => {
  it('thiếu tên việc: câu sau là tên', async () => {
    await a.askAi('tạo việc mới hạn mai')
    await a.askAi('ôn thi giải tích')
    expect(card().command).toMatchObject({ title: 'ôn thi giải tích', due: '2026-12-24' })
  })
  it('"tự tạo đi" khi chưa có gì thì hỏi tên', async () => {
    await a.askAi('tự tạo đi')
    expect(last().text).toContain('tạo việc gì')
    await a.askAi('ôn thi hạn t7')
    expect(card().command).toMatchObject({ title: 'ôn thi', due: '2026-12-26' })
  })
  it('chưa đoán được nhóm: hỏi, trả lời xong thì tạo luôn', async () => {
    h.tasks.splice(0)
    await a.askAi('tạo việc ôn thi hạn t7')
    await a.askAi('tạo đi')
    expect(last().text).toContain('CLB')
    await a.askAi('test public')
    expect(h.submit).toHaveBeenCalledWith(expect.objectContaining({ projectId: '12', title: 'ôn thi' }))
  })
  it('tên người lạ: để trống người làm và nói rõ', async () => {
    await a.askAi('tạo việc ôn thi giao cho Bình')
    expect(card().command).toMatchObject({ title: 'ôn thi', assigneeId: null })
    expect(card().note).toContain('Bình')
  })
})

describe('đoạn chat 2: nói tiếp về việc vừa tạo', () => {
  const Q = 'tạo lịch ôn thi cho t từ giới tới chủ nhật tuần này'
  beforeEach(() => {
    h.submit.mockImplementation(async (x: any) => { const t = { ...task(41, x.title, x.due, x.projectId), assigneeId: x.assigneeId, description: x.description ?? '' }; h.tasks.push(t); return { ok: true, value: t } })
    h.update.mockImplementation(async (id: string, patch: any) => ({ ok: true, value: Object.assign(h.tasks.find((t) => t.id === id), patch) }))
  })
  it('"cho t từ giới tới chủ nhật": tên gọn, giao cho mình, có khoảng thời gian', async () => {
    await a.askAi(Q)
    expect(card().command).toMatchObject({ title: 'ôn thi', assigneeId: 'me', start: '2026-12-23', due: '2026-12-27' })
    await a.askAi('tạo đi')
    expect(h.submit.mock.calls[0][0]).toMatchObject({ start: '2026-12-23', due: '2026-12-27' })
  })
  it.each(['thời gian từ bây giờ tới chủ nhật', 'thời gian diễn ra từ hôm nay tới chủ nhật'])('sau khi tạo: %s', async (q) => {
    await a.askAi('tạo việc ôn thi'); await a.askAi('tạo đi')
    await a.askAi(q)
    expect(card().command).toEqual({ kind: 'update', taskId: '41', changes: { due: '2026-12-27', start: '2026-12-23' } })
    await a.askAi('ok')
    expect(h.update).toHaveBeenCalledWith('41', { due: '2026-12-27', start: '2026-12-23' })
    await a.askAi(q)
    expect(last().text).toContain('đã đúng như vậy')
    expect(h.stream).not.toHaveBeenCalled()
  })
  it('"ôn thi đó", rồi "giao cho Huy", "đổi hạn sang t7", "xoá nó đi"', async () => {
    await a.askAi(Q); await a.askAi('tạo đi')
    await a.askAi('ôn thi đó')
    expect(last().text).toContain('"ôn thi": cần làm, hạn 27/12/2026')
    await a.askAi('giao cho Huy')
    expect(card().command).toMatchObject({ taskId: '41', changes: { assigneeId: 'huy' } })
    await a.askAi('ok'); await a.askAi('đổi hạn sang t7')
    expect(card().command).toMatchObject({ taskId: '41', changes: { due: '2026-12-26' } })
    await a.askAi('ok'); await a.askAi('xoá nó đi')
    expect(card().command).toEqual({ kind: 'delete', taskIds: ['41'] })
    expect(h.stream).not.toHaveBeenCalled(); expect(h.command).not.toHaveBeenCalled()
  })
  it('thẻ sửa đang chờ: nói thêm thì gộp vào, huỷ rồi vẫn nhớ đang nói việc nào', async () => {
    await a.askAi('tạo việc ôn thi'); await a.askAi('tạo đi')
    await a.askAi('thời gian từ hôm nay tới chủ nhật')
    await a.askAi('giao cho Huy')
    const want = { kind: 'update', taskId: '41', changes: { due: '2026-12-27', start: '2026-12-23', assigneeId: 'huy' } }
    expect(card().command).toEqual(want)
    expect(a.messages.value.filter((m) => m.action?.state === 'pending')).toHaveLength(1)
    await a.askAi('thôi'); await a.askAi('giao cho Huy')
    expect(card().command).toEqual({ ...want, changes: { assigneeId: 'huy' } })
    expect(h.command).not.toHaveBeenCalled()
  })
  it('chưa có việc nào: hỏi là việc gì, nhớ khoảng ngày', async () => {
    await a.askAi('thời gian diễn ra từ hôm nay tới chủ nhật')
    expect(last().text).toContain('việc nào')
    await a.askAi('ôn thi')
    expect(card().command).toMatchObject({ title: 'ôn thi', start: '2026-12-23', due: '2026-12-27' })
  })
  it('từ thứ 2 tới thứ 6 là cùng một tuần; "học từ vựng" không phải khoảng thời gian', async () => {
    await a.askAi('tạo việc trực nhật từ thứ 2 tới thứ 6')
    expect(card().command).toMatchObject({ title: 'trực nhật', start: '2026-12-28', due: '2027-01-01' })
    await a.askAi('tạo việc học từ vựng hạn t7')
    expect(card().command).toMatchObject({ title: 'học từ vựng', due: '2026-12-26' })
    expect(card().command).not.toHaveProperty('start')
  })
  it('câu hỏi thường sau khi tạo vẫn được trả lời', async () => {
    await a.askAi(Q); await a.askAi('tạo đi')
    await a.askAi('hôm nay có việc gì')
    expect(card().state).toBe('done')
    await a.askAi('lên kế hoạch ôn thi giúp mình')
    expect(h.stream).toHaveBeenCalled()
  })
})
