import { beforeEach, describe, expect, it, vi } from 'vitest'
import { mount } from '@vue/test-utils'

vi.useFakeTimers({ now: new Date('2026-12-28T03:00:00Z'), toFake: ['Date'] })
const ok = (value: any) => ({ ok: true, value })
const h = vi.hoisted(() => ({
  tasks: [] as any[], projects: [] as any[], groups: [] as any[], remote: { value: true },
  command: vi.fn(), stream: vi.fn(), submit: vi.fn(), addSub: vi.fn(), toggle: vi.fn(), removeSub: vi.fn(), rename: vi.fn(), comment: vi.fn(), update: vi.fn(),
  createGroup: vi.fn(), addMembers: vi.fn(), createChannel: vi.fn(), deleteChannel: vi.fn(), send: vi.fn(), invite: vi.fn(), saveInfo: vi.fn(), event: vi.fn(),
}))
vi.mock('@/features/workspace/tasks/taskStore', () => ({
  useTasks: () => ({
    tasks: { value: h.tasks }, projects: h.projects, meId: { value: 'me' }, remoteTasks: h.remote,
    taskById: (id: string) => h.tasks.find((t) => t.id === id), submitTask: h.submit, updateTaskRemote: h.update, deleteTasksRemote: vi.fn(),
    addSubtaskRemote: h.addSub, toggleSubtaskRemote: h.toggle, removeSubtaskRemote: h.removeSub, renameSubtaskRemote: h.rename, addCommentRemote: h.comment,
  }),
}))
vi.mock('@/features/workspace/composables/useProfile', () => ({
  useProfile: () => ({ user: { value: { id: 'me' } }, profile: { value: { displayName: 'Nhân' } }, firstName: { value: 'Nhân' } }),
}))
vi.mock('@/features/workspace/groups/useGroups', () => ({
  buildInviteUrl: (c: string) => `http://x/invite/${c}`,
  useGroups: () => ({
    person: (id: string) => ({ name: id === 'me' ? 'Nhân' : 'Huy Nguyễn' }), displayName: (_g: string, id: string) => (id === 'me' ? 'Nhân' : 'Huy Nguyễn'),
    groups: { value: h.groups }, group: (id: string) => h.groups.find((g) => g.id === id),
    createFromForm: h.createGroup, addMembersFromForm: h.addMembers, createChannelFromForm: h.createChannel, deleteChannelFromForm: h.deleteChannel,
    sendFromComposer: h.send, createInviteFromForm: h.invite, saveGroupInfo: h.saveInfo,
  }),
}))
vi.mock('@/features/workspace/calendar/useCalendar', () => ({ useCalendar: () => ({ createEventFromForm: h.event }) }))
vi.mock('@/features/workspace/assistant/assistantService', async (orig) => ({ ...(await orig<object>()), streamChat: h.stream, runAiCommand: h.command }))

import { needsAppTools, toAppCommand } from '@/features/workspace/assistant/appActions'
import { findDue, fold, toTaskCommand } from '@/features/workspace/assistant/assistantActions'
import AssistantActionCard from '@/features/workspace/assistant/AssistantActionCard.vue'
import { __resetAssistant, useAssistant } from '@/features/workspace/assistant/useAssistant'

const reply = (command: any, extra = {}) => ({ command, reply: null, tool: null, notCommand: false, note: null, more: [], ...extra })
let a: ReturnType<typeof useAssistant>
const last = () => a.messages.value[a.messages.value.length - 1]
const cardMsg = () => [...a.messages.value].reverse().find((m) => m.action)!

beforeEach(() => {
  sessionStorage.clear(); __resetAssistant(); vi.resetAllMocks()
  h.remote.value = true
  h.tasks.splice(0, 9,
    { id: '5', key: 5, title: 'Viết báo cáo', due: '', projectId: '12', status: 'doing', priority: 'medium', assigneeId: 'me', reviewerId: null,
      subtasks: [{ id: '51', title: 'Lập dàn ý', done: true }, { id: '52', title: 'Viết chương 1', done: false }] },
    { id: '6', key: 6, title: 'Ôn thi', due: '', projectId: '12', status: 'todo', priority: 'medium', assigneeId: 'me', reviewerId: null, subtasks: [] })
  h.projects.splice(0, 9, { id: '12', name: 'Đồ án mạng' })
  h.groups.splice(0, 9, { id: '12', name: 'Đồ án mạng', description: 'd', color: '#112233', isPublic: true, members: [{ userId: 'me' }, { userId: 'huy' }],
    channels: [{ id: '1', name: 'thông-báo', type: 'announcement', categoryId: 'c0' }, { id: '2', name: 'chung', type: 'text', categoryId: 'c1' }, { id: '3', name: 'báo-cáo', type: 'text', categoryId: 'c1' }] })
  a = useAssistant()
})
const ctx = () => ({ tasks: h.tasks, projects: h.projects, me: 'me', people: [], today: '2026-12-28' })

describe('needsAppTools: câu nào là việc con, nhóm, kênh, tin nhắn, lịch', () => {
  it.each([
    'chia nhỏ việc viết báo cáo', 'chia việc viết báo cáo thành 4 bước', 'chia việc nhỏ cho viết báo cáo', 'tách việc viết báo cáo ra', 'thêm việc con in tài liệu vào việc viết báo cáo',
    'đánh dấu xong việc con viết chương 1 của viết báo cáo', 'việc con viết chương 1 xong rồi', 'xoá việc con lập dàn ý', 'thêm checklist cho việc ôn thi',
    'tạo việc Demo gồm các bước quay video, cắt video', 'tạo nhóm chat Ôn thi với Huy', 'tạo nhóm', 'tao nhom chat on thi', 'tạo giúp mình một nhóm tên CLB', 'bạn có thể tạo nhóm Ôn thi được không?',
    'lập group ôn thi', 'xoá nhóm CLB', 'đổi tên nhóm đồ án mạng thành NT106', 'tạo kênh tài liệu', 'thêm kênh thông báo vào nhóm', 'xoá kênh báo-cáo', 'thêm Huy vào nhóm đồ án mạng',
    'mời Huy và An vào nhóm', 'lấy link mời nhóm', 'tạo mã mời', 'nhắn vào nhóm là mai họp', 'gửi tin vào kênh chung: mai nghỉ', 'đăng thông báo lên kênh thông-báo', 'thông báo cho cả nhóm mai họp',
    'bình luận vào việc viết báo cáo là đã xong chương 1', 'đặt lịch họp nhóm 9h thứ 6', 'tạo lịch họp mai 14h', 'tạo sự kiện demo ngày 5/1', 'thêm mô tả cho việc viết báo cáo', 'đổi người duyệt việc viết báo cáo thành Huy',
    'tạo việc mua nước và tạo nhóm chat hậu cần',
  ])('có: %s', (q) => expect(needsAppTools(q, ctx())).toBe(true))

  it.each([
    'tạo việc Họp nhóm', 'thêm lịch ôn thi', 'tạo việc lập nhóm nghiên cứu', 'tạo việc nhờ Huy in slide', 'tạo việc viết báo cáo trong nhóm Đồ án mạng', 'đánh dấu xong viết báo cáo',
    'giao việc viết báo cáo cho Huy', 'làm sao để tạo nhóm?', 'việc con nào chưa xong', 'nhóm mình đang làm gì', 'Nhân đang làm gì trong nhóm', 'ai đang làm việc trong nhóm', 'nhóm có mấy người',
    'hôm nay ăn gì', 'xoá việc viết báo cáo', 'gửi duyệt việc viết báo cáo', 'chuyển viết báo cáo sang chờ duyệt', 'tiến độ nhóm tới đâu rồi', 'có bình luận nào mới không', 'giao cho Huy', 'tạo đi',
  ])('không: %s', (q) => expect(needsAppTools(q, ctx())).toBe(false))
})

describe('kiểm khuôn lệnh máy chủ trả về', () => {
  it('nhận lệnh đúng, bỏ trường lạ', () => {
    expect(toAppCommand({ kind: 'subtasks', taskId: '5', items: [' A ', '', 3], hack: 1 })).toEqual({ kind: 'subtasks', taskId: '5', items: ['A'] })
    expect(toAppCommand({ kind: 'group-create', name: 'Ôn thi', members: [{ id: 'huy', name: 'Huy' }, { id: 1 }] })).toEqual({ kind: 'group-create', name: 'Ôn thi', members: [{ id: 'huy', name: 'Huy' }] })
    expect(toTaskCommand({ kind: 'create', title: 'A', subtasks: ['x', ''] })).toMatchObject({ subtasks: ['x'] })
    expect(toTaskCommand({ kind: 'update', taskId: '5', changes: { description: 'abc', reviewerId: null } })).toEqual({ kind: 'update', taskId: '5', changes: { description: 'abc', reviewerId: null } })
  })
  it.each([null, { kind: 'subtasks', taskId: '5', items: [] }, { kind: 'subtask-update', taskId: '5', subtaskIds: ['51'] }, { kind: 'group-create', name: ' ' }, { kind: 'channel-delete', groupId: '12' },
    { kind: 'message', groupId: '12', text: '' }, { kind: 'event', title: 'A', date: '5/1' }, { kind: 'group-delete', groupId: '12' }])('từ chối: %j', (raw) => expect(toAppCommand(raw)).toBeNull())
})

describe('từ câu nhắn tới lúc làm xong', () => {
  it('chia nhỏ việc: chưa bấm thì chưa thêm gì, "ok" thì thêm lần lượt', async () => {
    h.command.mockResolvedValue(reply({ kind: 'subtasks', taskId: '5', items: ['Bước 1', 'Bước 2'] }, { note: 'gợi ý' }))
    h.addSub.mockResolvedValue(ok({}))
    await a.askAi('chia nhỏ việc viết báo cáo')
    expect(h.addSub).not.toHaveBeenCalled()
    await a.askAi('ok')
    expect(h.addSub.mock.calls).toEqual([['5', 'Bước 1'], ['5', 'Bước 2']])
    expect(last().text).toBe('Đã thêm 2 việc con vào "Viết báo cáo".')
  })
  it('lỗi giữa chừng: thẻ chỉ giữ việc chưa thêm', async () => {
    h.command.mockResolvedValue(reply({ kind: 'subtasks', taskId: '5', items: ['A', 'B'] }))
    h.addSub.mockResolvedValueOnce(ok({})).mockResolvedValueOnce({ ok: false, error: 'mất mạng' })
    await a.askAi('thêm việc con A, B vào viết báo cáo')
    await a.confirmAction(cardMsg().id, cardMsg().action!.command)
    expect(cardMsg().action).toMatchObject({ state: 'error', command: { items: ['B'] } })
  })
  it('đánh dấu xong việc con không sửa việc lớn, không đảo việc con đã xong', async () => {
    h.command.mockResolvedValue(reply({ kind: 'subtask-update', taskId: '5', subtaskIds: ['51', '52'], done: true }))
    h.toggle.mockResolvedValue(ok({}))
    await a.askAi('đánh dấu xong việc con viết chương 1 của viết báo cáo')
    await a.askAi('ok')
    expect(h.toggle.mock.calls).toEqual([['5', '52']])
    expect(h.update).not.toHaveBeenCalled()
  })
  it('xoá việc con, xoá kênh: nhắn "ok" không chạy, phải bấm nút', async () => {
    h.command.mockResolvedValue(reply({ kind: 'channel-delete', groupId: '12', channelId: '3' }))
    h.deleteChannel.mockResolvedValue(ok(null))
    await a.askAi('xoá kênh báo-cáo')
    await a.askAi('ok')
    expect(h.deleteChannel).not.toHaveBeenCalled()
    await a.confirmAction(cardMsg().id, cardMsg().action!.command)
    expect(cardMsg().text).toBe('Đã xoá kênh báo-cáo.')
  })
  it('tạo nhóm: hỏi tên rồi ghép câu trả lời, kể cả khi tên trùng một việc', async () => {
    h.command.mockResolvedValueOnce(reply(null, { reply: 'Bạn muốn đặt tên nhóm là gì?' })).mockResolvedValueOnce(reply({ kind: 'group-create', name: 'Ôn thi', members: [{ id: 'huy', name: 'Huy' }] }))
    h.createGroup.mockResolvedValue(ok({ id: '99', name: 'Ôn thi' }))
    await a.askAi('tạo nhóm chat với Huy')
    await a.askAi('Ôn thi')
    expect(h.command.mock.calls[1][0]).toBe('tạo nhóm chat với Huy (bổ sung: Ôn thi)')
    expect(a.messages.value.filter((m) => m.role === 'user').map((m) => m.text)).toEqual(['tạo nhóm chat với Huy', 'Ôn thi'])
    await a.askAi('tạo đi')
    expect(h.createGroup).toHaveBeenCalledWith(expect.objectContaining({ name: 'Ôn thi', memberIds: ['huy'], isPublic: false }))
    expect(cardMsg().action).toMatchObject({ state: 'done', open: { groupId: '99' } })
  })
  it('đang hỏi tên nhóm mà nhắn "thôi" thì bỏ', async () => {
    h.command.mockResolvedValue(reply(null, { reply: 'Bạn muốn đặt tên nhóm là gì?' }))
    await a.askAi('tạo nhóm chat')
    await a.askAi('thôi')
    expect(h.command).toHaveBeenCalledTimes(1)
    expect(last().text).toContain('Đã huỷ')
  })
  it('tạo việc kèm việc con; việc con lỗi thì không tạo lại việc', async () => {
    h.command.mockResolvedValue(reply({ kind: 'create', title: 'Demo', projectId: '12', due: '', priority: 'medium', assigneeId: 'me', subtasks: ['quay', 'cắt'] }))
    h.submit.mockResolvedValue(ok({ id: '7', key: 7, title: 'Demo' }))
    h.addSub.mockResolvedValueOnce(ok({})).mockResolvedValueOnce({ ok: false, error: 'mất mạng' })
    await a.askAi('tạo việc Demo gồm các bước quay, cắt')
    await a.askAi('ok')
    expect(h.addSub.mock.calls).toEqual([['7', 'quay'], ['7', 'cắt']])
    expect(cardMsg().action!.state).toBe('done')
    expect(cardMsg().text).toContain('Chưa thêm được việc con cắt')
  })
  it('kênh, tin nhắn, thành viên, link mời, đổi tên nhóm, lịch gọi đúng hàm', async () => {
    const run = async (c: any) => { h.command.mockResolvedValue(reply(c)); await a.askAi('tạo nhóm x'); await a.confirmAction(cardMsg().id, c); return cardMsg().text }
    h.createChannel.mockResolvedValue(ok({ id: '9', name: 'tài-liệu' })); h.send.mockResolvedValue(ok({})); h.addMembers.mockResolvedValue(ok(1))
    h.invite.mockResolvedValue(ok('ABC')); h.saveInfo.mockResolvedValue(ok({ name: 'NT106' })); h.event.mockResolvedValue(ok({ event: { title: 'Họp' } }))
    await run({ kind: 'channel-create', groupId: '12', name: 'tài liệu', channelType: 'text' })
    expect(h.createChannel).toHaveBeenCalledWith('12', { name: 'tài liệu', type: 'text', categoryId: 'c1' })
    await run({ kind: 'message', groupId: '12', channelId: '2', text: 'Mai họp' })
    expect(h.send).toHaveBeenCalledWith('12', '2', 'Mai họp')
    await run({ kind: 'group-add', groupId: '12', members: [{ id: 'lan', name: 'Lan' }] })
    expect(h.addMembers).toHaveBeenCalledWith('12', ['lan'])
    expect(await run({ kind: 'group-invite', groupId: '12' })).toContain('http://x/invite/ABC')
    await run({ kind: 'group-rename', groupId: '12', name: 'NT106' })
    expect(h.saveInfo).toHaveBeenCalledWith('12', { name: 'NT106', description: 'd', color: '#112233', isPublic: true })
    await run({ kind: 'event', title: 'Họp', date: '2027-01-01', start: '09:00', end: '10:00', location: '', members: [] })
    expect(h.event).toHaveBeenCalledWith(expect.objectContaining({ title: 'Họp', start: '09:00' }), false)
  })
  it('không phải lệnh thì trả lời như chat; chưa đăng nhập thì nói rõ', async () => {
    h.command.mockResolvedValue(reply(null, { notCommand: true }))
    h.stream.mockImplementation(async (i: any) => i.onChunk('chữ của AI'))
    await a.askAi('tạo nhóm kiểu này hay đó')
    expect(h.stream).toHaveBeenCalledTimes(1)
    h.remote.value = false
    await a.askAi('tạo nhóm chat Ôn thi')
    expect(h.command).toHaveBeenCalledTimes(1)
    expect(last().text).toContain('đăng nhập')
  })
})

describe('thẻ xác nhận', () => {
  const people = [{ id: 'huy', name: 'Huy' }, { id: 'an', name: 'An' }]
  const card = (command: any) => mount(AssistantActionCard, { props: { action: { command, state: 'pending' }, people } })
  it('tin nhắn chưa chọn nhóm: chọn nhóm thì có sẵn kênh chat đầu tiên, rồi mới xác nhận được', async () => {
    const w = card({ kind: 'message', groupId: null, channelId: null, text: 'Mai họp' })
    const go = w.get('[data-test="action-confirm"]')
    expect(go.attributes('disabled')).toBeDefined()
    await w.get('[data-test="action-group"]').setValue('12')
    expect(go.attributes('disabled')).toBeUndefined()
    await go.trigger('click')
    expect(w.emitted('confirm')![0]).toEqual([{ kind: 'message', groupId: '12', channelId: '2', text: 'Mai họp' }])
  })
  it('sửa và bỏ bớt việc con gợi ý; thêm người vào nhóm', async () => {
    const w = card({ kind: 'subtasks', taskId: '5', items: ['A', 'B'] })
    await w.findAll('[data-test="action-subtask"]')[0].setValue('A1')
    await w.get('[aria-label="Bỏ việc con 2"]').trigger('click')
    await w.get('[data-test="action-confirm"]').trigger('click')
    expect(w.emitted('confirm')![0]).toEqual([{ kind: 'subtasks', taskId: '5', items: ['A1'] }])
    const g = card({ kind: 'group-create', name: 'Ôn thi', members: [] })
    await g.get('[data-test="action-add-member"]').setValue('an')
    await g.get('[data-test="action-confirm"]').trigger('click')
    expect(g.emitted('confirm')![0]).toEqual([{ kind: 'group-create', name: 'Ôn thi', members: [{ id: 'an', name: 'An' }] }])
  })
  it('xoá kênh: nút đỏ ghi Xoá kèm cảnh báo; sự kiện thiếu giờ thì chưa xác nhận được', () => {
    const w = card({ kind: 'channel-delete', groupId: '12', channelId: '3' })
    expect(w.get('[data-test="action-confirm"]').text()).toBe('Xoá')
    expect(w.text()).toContain('mọi tin nhắn')
    expect(card({ kind: 'event', title: 'Họp', date: '2027-01-01', start: '', end: '', location: '', members: [] }).get('[data-test="action-confirm"]').attributes('disabled')).toBeDefined()
  })
})

describe('đoạn chat thật bị hỏi vòng vòng ngày 28/12/2026', () => {
  const chat = (text: string) => h.stream.mockImplementationOnce(async (i: any) => i.onChunk(text))
  it('"thêm ôn thi DSA vào thứ 7" ra thẻ ngay, không gọi AI, không hỏi gì', async () => {
    await a.askAi('thêm ôn thi DSA vào thứ 7')
    expect(cardMsg().action!.command).toMatchObject({ kind: 'create', title: 'ôn thi DSA', due: '2027-01-02', projectId: '12', assigneeId: 'me' })
    expect(h.command).not.toHaveBeenCalled()
    expect(h.stream).not.toHaveBeenCalled()
    await a.askAi('chủ nhật')
    expect(cardMsg().action!.command).toMatchObject({ due: '2027-01-03' })
    await a.askAi('chưa thấy')
    expect(last().text).toContain('Xác nhận')
    h.submit.mockResolvedValue(ok({ id: '7', key: 7, title: 'ôn thi DSA' }))
    await a.askAi('đúng')
    expect(h.submit).toHaveBeenCalledTimes(1)
  })
  it.each(['thêm ôn thi DSA', 'nhắc mình nộp bài', 'thứ 7 thêm ôn thi DSA giúp mình'])('"%s" đi đường lệnh, không rơi vào chat', async (q) => {
    h.command.mockResolvedValue(reply({ kind: 'create', title: 'X', projectId: '12', due: '', priority: 'medium', assigneeId: 'me' }))
    await a.askAi(q)
    expect(h.command).toHaveBeenCalledTimes(1)
    expect(h.stream).not.toHaveBeenCalled()
  })
  it('AI chat nói "đã tạo" khi chưa tạo: đọc lại như lệnh, không ra thì nói thật', async () => {
    h.command.mockResolvedValue(reply(null, { notCommand: true }))
    chat('Mình đã tạo công việc "CNtest" (hạn 03/01/2027) cho bạn nhé.')
    await a.askAi('cho CNtest')
    expect(h.command).toHaveBeenCalledTimes(1)
    expect(a.messages.value.some((m) => m.role === 'bot' && m.text.includes('đã tạo công việc'))).toBe(false)
    expect(last().text).toContain('chưa làm gì')
    expect(a.messages.value.filter((m) => m.role === 'user')).toHaveLength(1)
  })
  it('AI chat đề nghị tạo rồi người dùng nhắn "đúng": ra thẻ, kèm cả hội thoại', async () => {
    h.command.mockResolvedValueOnce(reply(null, { notCommand: true }))
    chat('Bạn muốn mình tạo công việc "Ôn thi DSA" với hạn là Chủ nhật (03/01/2027) không?')
    await a.askAi('Ôn thi DSA chủ nhật')
    h.command.mockResolvedValueOnce(reply({ kind: 'create', title: 'Ôn thi DSA', projectId: '12', due: '2027-01-03', priority: 'medium', assigneeId: 'me' }))
    await a.askAi('đúng')
    expect(h.stream).toHaveBeenCalledTimes(1)
    expect(h.command.mock.calls[1][3].at(-1)).toMatchObject({ role: 'assistant', content: expect.stringContaining('Ôn thi DSA') })
    expect(cardMsg().action!.state).toBe('pending')
  })
  it('câu hỏi kiến thức bình thường không bị đụng tới', async () => {
    chat('Mảng truy cập nhanh hơn danh sách liên kết.')
    await a.askAi('mảng khác gì danh sách liên kết?')
    expect(h.command).not.toHaveBeenCalled()
    expect(last().text).toContain('Mảng')
  })
  it('thẻ đang chờ: nhóm, người làm, nhắc lại tên, hỏi thành viên đều hiểu, không gọi AI', async () => {
    h.projects.push({ id: '13', name: 'CNtest' })
    h.groups.push({ id: '13', name: 'CNtest', members: [{ userId: 'me' }, { userId: 'huy' }], channels: [] })
    await a.askAi('thêm ôn thi DSA vào thứ 7')
    await a.askAi('cho CNtest')
    expect(cardMsg().action!.command).toMatchObject({ title: 'ôn thi DSA', projectId: '13' })
    await a.askAi('Huy Nguyễn')
    expect(cardMsg().action!.command).toMatchObject({ assigneeId: 'huy' })
    await a.askAi('tôi')
    expect(cardMsg().action!.command).toMatchObject({ assigneeId: 'me', projectId: '13' })
    await a.askAi('nhóm có ai')
    expect(last().text).toBe('Nhóm CNtest có 2 người: bạn, Huy Nguyễn.')
    await a.askAi('ôn thi DSA')
    expect(last().text).toContain('đã sẵn sàng')
    h.submit.mockResolvedValue(ok({ id: '7', key: 7, title: 'ôn thi DSA' }))
    await a.askAi('đúng')
    expect(h.submit).toHaveBeenCalledTimes(1)
    expect(a.messages.value.filter((m) => m.action?.state === 'pending')).toEqual([])
    expect([h.command, h.stream].map((f) => f.mock.calls.length)).toEqual([0, 0])
  })
  it('AI chat báo CẦN_LÀM (kể cả từng mẩu): chuyển sang thẻ, chữ đó không bao giờ hiện', async () => {
    const seen: string[] = []
    h.stream.mockImplementationOnce(async (i: any) => { for (const c of ['CẦN', '_L', 'ÀM']) { i.onChunk(c); seen.push(last().text) } })
    h.command.mockResolvedValueOnce(reply({ kind: 'create', title: 'Nộp lab 5', projectId: '12', due: '2026-12-29', priority: 'medium', assigneeId: 'me' }))
    await a.askAi('mai phải nộp lab 5 đó nha')
    expect(seen.join('')).toBe('')
    expect(cardMsg().action!.command).toMatchObject({ title: 'Nộp lab 5' })
    expect(a.messages.value.some((m) => /CẦN/.test(m.text))).toBe(false)
  })
  it('chữ thường bắt đầu giống CẦN vẫn hiện đủ', async () => {
    h.stream.mockImplementationOnce(async (i: any) => { for (const c of ['Cần', ' lưu', ' ý hạn nộp.']) i.onChunk(c) })
    await a.askAi('đi phỏng vấn cần chuẩn bị tinh thần ra sao?')
    expect(last().text).toBe('Cần lưu ý hạn nộp.')
  })
  it('tạo trùng tên việc đang mở thì báo trên thẻ', async () => {
    await a.askAi('thêm ôn thi vào thứ 7')
    expect(cardMsg().action!.note).toContain('đang có sẵn việc "Ôn thi"')
  })
  it('sửa hạn trên thẻ: dòng chữ phía trên đổi theo, "ok" tạo đúng bản đã sửa', async () => {
    h.command.mockResolvedValue(reply({ kind: 'create', title: 'ôn thi dsa', projectId: '12', due: '', priority: 'medium', assigneeId: 'me' }))
    await a.askAi('thêm ôn thi dsa')
    expect(cardMsg().text).toContain('chưa đặt hạn')
    const w = mount(AssistantActionCard, { props: { action: cardMsg().action!, people: [{ id: 'me', name: 'testAI' }] } })
    await w.find('[data-test="action-due"]').setValue('2026-12-30')
    const edits = w.emitted('edit')!
    a.editAction(cardMsg().id, edits.at(-1)![0] as any)
    expect(cardMsg().text).toContain('hạn 30/12/2026')
    expect(cardMsg().text).not.toContain('chưa đặt hạn')
    // Đổi tên thành việc đã có rồi đổi lại: lời nhắc trùng hiện rồi mất
    a.editAction(cardMsg().id, { ...(cardMsg().action!.command as any), title: 'Ôn thi' })
    expect(cardMsg().action!.note).toContain('đang có sẵn việc')
    a.editAction(cardMsg().id, { ...(cardMsg().action!.command as any), title: 'ôn thi $& dsa' })
    expect(cardMsg().action!.note).toBeUndefined()
    expect(cardMsg().text).toContain('"ôn thi $& dsa"')
    h.submit.mockResolvedValue(ok({ id: '7', key: 7, title: 'ôn thi dsa' }))
    await a.askAi('ok')
    expect(h.submit).toHaveBeenCalledWith(expect.objectContaining({ due: '2026-12-30' }))
  })
  it.each([
    ['ngày 30', '2026-12-30'], ['ngày 5', '2027-01-05'], ['mùng 5', '2027-01-05'], ['30 tháng 12', '2026-12-30'], ['5 tháng 1', '2027-01-05'],
    ['ngày 5 tháng sau', '2027-01-05'], ['mai', '2026-12-29'], ['sáng mai', '2026-12-29'], ['mai nhé', '2026-12-29'], ['hai ngày nữa', '2026-12-30'],
    ['sau 2 ngày', '2026-12-30'], ['bữa nay', '2026-12-28'], ['cuối năm', '2026-12-31'], ['thứ hai', '2026-12-28'],
  ])('"thêm ôn thi dsa %s" → hạn %s', async (q, due) => {
    await a.askAi(`thêm ôn thi dsa ${q}`)
    expect(cardMsg().action!.command).toMatchObject({ kind: 'create', title: 'ôn thi dsa', due })
    expect(h.command).not.toHaveBeenCalled()
  })
  it.each(['mỗi ngày 30 phút', 'gặp mai', 'họp 2 tháng 1 lần', 'giao cho mai', 'làm ngày 30 trang'])('"%s" không bị đọc thành hạn', (q) => {
    expect(findDue(fold(q), '2026-12-28')).toBeNull()
  })
})

describe('ngày bắt đầu và danh sách người nhận', () => {
  const people = [{ id: 'me', name: 'Mình' }, { id: 'huy', name: 'Huy' }, { id: 'la', name: 'Người Nhóm Khác' }]
  const make = (command: any) => mount(AssistantActionCard, { props: { action: { command, state: 'pending' }, people } })
  const base = { kind: 'create', title: 'ôn dsa', projectId: '12', due: '2027-01-03', priority: 'medium', assigneeId: 'me' }
  it.each([
    ['thêm task ôn dsa bắt đầu thứ 4 hạn chủ nhật', '2026-12-30', '2027-01-03'],
    ['thêm task ôn dsa từ thứ 4 tới chủ nhật', '2026-12-30', '2027-01-03'],
    ['thêm task ôn dsa hạn chủ nhật, bắt đầu từ hôm nay', '2026-12-28', '2027-01-03'],
    ['thêm task ôn dsa bắt đầu ngày 30', '2026-12-30', ''],
  ])('%s', async (q, start, due) => {
    await a.askAi(q)
    expect(cardMsg().action!.command).toMatchObject({ title: 'ôn dsa', start, due })
  })
  it('đang chờ thẻ: "bắt đầu thứ 4" chỉ đổi ngày bắt đầu, xác nhận thì lưu cả hai ngày', async () => {
    await a.askAi('thêm task ôn dsa vào chủ nhật tuần này')
    await a.askAi('bắt đầu thứ 4')
    expect(cardMsg().action!.command).toMatchObject({ start: '2026-12-30', due: '2027-01-03' })
    expect(cardMsg().text).toContain('từ 30/12/2026 đến 03/01/2027')
    h.submit.mockResolvedValue(ok({ id: '7', key: 7, title: 'ôn dsa' }))
    await a.askAi('ok')
    expect(h.submit).toHaveBeenCalledWith(expect.objectContaining({ start: '2026-12-30', due: '2027-01-03' }))
  })
  it('thẻ luôn có ô ngày bắt đầu; bắt đầu sau hạn thì báo và khoá nút', async () => {
    const w = make(base)
    const go = w.get('[data-test="action-confirm"]')
    await w.get('[data-test="action-start"]').setValue('2027-01-05')
    expect(go.attributes('disabled')).toBeDefined()
    expect(w.text()).toContain('trước hoặc trùng hạn chót')
    await w.get('[data-test="action-start"]').setValue('2027-01-01')
    await go.trigger('click')
    expect(w.emitted('confirm')![0]).toEqual([{ ...base, start: '2027-01-01' }])
  })
  it('chỉ hiện người trong nhóm đang chọn', () => {
    const names = make(base).findAll('[data-test="action-assignee"] option').map((o) => o.text())
    expect(names).toContain('Huy')
    expect(names).not.toContain('Người Nhóm Khác')
    expect(make({ ...base, assigneeId: 'la' }).text()).toContain('Người Nhóm Khác (không ở nhóm này)')
  })
})
