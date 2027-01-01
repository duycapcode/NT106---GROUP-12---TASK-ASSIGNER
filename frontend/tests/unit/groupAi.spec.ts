import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { AI_BOT_ID } from '@/features/workspace/groups/data'
import {
  describeGroupAiError,
  detectMode,
  tasksContext,
  type GroupAiRequest,
  type GroupAiResponder,
} from '@/features/workspace/groups/groupAiService'
import { useWorkspace } from '@/features/workspace/composables/useWorkspace'
import { AI_MENTION, AI_TAG } from '@/features/workspace/groups/groupAiChat'
import { __resetGroups, useGroups } from '@/features/workspace/groups/useGroups'
import type { Task } from '@/features/workspace/types'

let g: ReturnType<typeof useGroups>
let calls: GroupAiRequest[]

/** Responder giả: ghi lại yêu cầu, trả lời theo hàm truyền vào. */
function fakeResponder(answer: (req: GroupAiRequest) => ReturnType<GroupAiResponder>): GroupAiResponder {
  return (req) => {
    calls.push(req)
    return answer(req)
  }
}

function setup(responder: GroupAiResponder) {
  calls = []
  __resetGroups({ aiDelay: 900, aiResponder: responder })
  g = useGroups()
}

const lastIn = (channelId: string) => g.channelMessages(channelId).at(-1)!

afterEach(() => {
  __resetGroups({ aiDelay: 900 })
})

describe('Nhận biết yêu cầu', () => {
  it('kế hoạch ưu tiên hơn tóm tắt; còn lại là hỏi tự do', () => {
    expect(detectMode('lap ke hoach cho buoi demo')).toBe('plan')
    expect(detectMode('chia viec giup minh')).toBe('plan')
    expect(detectMode('tom tat kenh hom nay')).toBe('summary')
    expect(detectMode('tom tat roi lap ke hoach')).toBe('plan')
    expect(detectMode('ai dang lam slide?')).toBe('ask')
  })
})

describe('Dữ liệu công việc gửi cho AI', () => {
  const task = (over: Partial<Task>): Task =>
    ({ key: 1, title: 'Việc', status: 'todo', due: '2026-12-16', assigneeId: null, ...over }) as Task

  it('bỏ việc đã xong, xếp theo hạn, ghi tình trạng hạn bằng chữ và người phụ trách', () => {
    const text = tasksContext(
      [
        task({ key: 3, title: 'Làm slide', due: '2026-12-18', assigneeId: 'thu-ha', status: 'doing' }),
        task({ key: 1, title: 'Viết báo cáo', due: '2026-12-14' }),
        task({ key: 2, title: 'Đã xong', status: 'done' }),
        task({ key: 4, title: 'Họp nhóm', due: '2026-12-16' }),
      ],
      (id) => (id === 'thu-ha' ? 'Thu Hà' : id),
      '2026-12-16',
    )
    const lines = text.split('\n')
    expect(lines).toHaveLength(3)
    expect(lines[0]).toMatch(/^- TF-1 \| Viết báo cáo \| .+ \| ĐÃ TRỄ 2 ngày .+ \| chưa giao$/)
    expect(lines[1]).toContain('HẠN HÔM NAY')
    expect(lines[2]).toMatch(/TF-3 \| Làm slide .+ còn 2 ngày .+ \| Thu Hà$/)
  })
})

describe('Thông báo lỗi', () => {
  it('đổi lỗi kỹ thuật thành câu dễ hiểu', () => {
    expect(describeGroupAiError(new Error('User chưa đăng nhập'))).toMatch(/đăng nhập tài khoản thật/)
    expect(describeGroupAiError(new Error('API Error: 503 Service Unavailable'))).toMatch(/API key/)
    expect(describeGroupAiError(new Error('API Error: 409 Conflict'))).toMatch(/chờ chút/)
    expect(describeGroupAiError(new TypeError('Failed to fetch'))).toMatch(/backend/)
  })
})

describe('Trợ lý AI gọi AI thật', () => {
  beforeEach(() => vi.useRealTimers())

  it('lập kế hoạch: gửi chủ đề và tin gần đây, hiện kế hoạch AI, tạo được công việc', async () => {
    setup(
      fakeResponder(async () => ({
        text: 'Mình đã lập kế hoạch 3 bước cho “buổi demo”.',
        plan: [
          { title: 'Chuẩn bị kịch bản', due: '2026-12-17', priority: 'high' },
          { title: 'Tập dượt', due: '2026-12-18', priority: 'medium' },
          { title: 'Chụp ảnh dự phòng', due: '2026-12-18', priority: 'low' },
        ],
      })),
    )
    g.sendMessage('g-launch', 'c-general', 'Mai demo lúc 9h nhé')
    g.sendMessage('g-launch', 'c-general', '@Trợ lý AI lập kế hoạch cho buổi demo')
    expect(g.typing.value['c-general']).toContain(AI_BOT_ID)

    await vi.waitFor(() => expect(lastIn('c-general').authorId).toBe(AI_BOT_ID))
    expect(g.typing.value['c-general']).not.toContain(AI_BOT_ID)

    const req = calls[0]
    expect(req.mode).toBe('plan')
    expect(req.topic).toBe('buổi demo')
    expect(req.channelName).toBe('chung')
    expect(req.messages.at(-1)!.text).toBe('Mai demo lúc 9h nhé') // câu gọi bot không gửi kèm
    expect(req.messages.some((m) => m.text.includes('@Trợ lý AI'))).toBe(false)

    const reply = lastIn('c-general')
    expect(reply.embed?.type).toBe('plan')
    if (reply.embed?.type !== 'plan') return
    expect(reply.embed.title).toBe('Kế hoạch: buổi demo')
    expect(reply.embed.items.map((i) => i.title)).toEqual(['Chuẩn bị kịch bản', 'Tập dượt', 'Chụp ảnh dự phòng'])
    expect(g.createPlanTasks(reply.id)).toEqual({ ok: true, value: 3 })
  })

  it('hỏi tự do: gửi kèm công việc của nhóm, trả lời bằng chữ của AI', async () => {
    setup(fakeResponder(async () => ({ text: 'Thu Hà đang làm slide.', plan: null })))
    g.sendMessage('g-launch', 'c-general', '@Trợ lý AI ai đang làm slide?')
    await vi.waitFor(() => expect(lastIn('c-general').authorId).toBe(AI_BOT_ID))
    expect(calls[0].mode).toBe('ask')
    expect(calls[0].question).toBe('ai đang làm slide?')
    expect(calls[0].tasks).toMatch(/TF-\d+/)
    expect(lastIn('c-general').text).toBe('Thu Hà đang làm slide.')
    expect(lastIn('c-general').embed ?? null).toBeNull()
  })

  it('AI lỗi khi lập kế hoạch: báo lý do và vẫn đưa kế hoạch mẫu', async () => {
    setup(fakeResponder(async () => Promise.reject(new Error('API Error: 503 Service Unavailable'))))
    g.sendMessage('g-launch', 'c-general', '@Trợ lý AI lập kế hoạch cho buổi demo')
    await vi.waitFor(() => expect(lastIn('c-general').authorId).toBe(AI_BOT_ID))
    const reply = lastIn('c-general')
    expect(reply.text).toMatch(/API key/)
    expect(reply.text).toMatch(/mẫu có sẵn/)
    expect(reply.embed?.type).toBe('plan')
    expect(g.typing.value['c-general']).not.toContain(AI_BOT_ID)
  })

  it('AI lỗi khi hỏi tự do: chỉ báo lý do', async () => {
    setup(fakeResponder(async () => Promise.reject(new Error('User chưa đăng nhập'))))
    g.sendMessage('g-launch', 'c-general', '@Trợ lý AI ai đang làm slide?')
    await vi.waitFor(() => expect(lastIn('c-general').authorId).toBe(AI_BOT_ID))
    expect(lastIn('c-general').text).toMatch(/^Cần đăng nhập tài khoản thật/)
  })
})

describe('Hỏi AI về một tin nhắn (kiểu Meta AI)', () => {
  beforeEach(() => vi.useRealTimers())

  it('gửi tin cần phân tích cùng các tin trước nó, AI trả lời ngay dưới tin', async () => {
    setup(fakeResponder(async () => ({ text: '- Hà nhờ cả nhóm chốt kịch bản trước thứ 4.\nGợi ý trả lời: Ok, mình nhận phần mở đầu.', plan: null })))
    g.sendMessage('g-launch', 'c-general', 'Mai demo lúc 9h nhé')
    const asked = g.sendMessage('g-launch', 'c-general', 'Mọi người chốt kịch bản trước thứ 4 nha')
    g.sendMessage('g-launch', 'c-general', 'Tin gửi sau, không được gửi kèm')
    if (!asked.ok) throw new Error(asked.error)

    expect(g.canAskAI(asked.value)).toBe(true)
    expect(g.askAIAboutMessage(asked.value.id)).toEqual({ ok: true, value: true })
    expect(g.typing.value['c-general']).toContain(AI_BOT_ID)

    await vi.waitFor(() => expect(lastIn('c-general').authorId).toBe(AI_BOT_ID))
    const req = calls[0]
    expect(req.mode).toBe('message')
    expect(req.target?.text).toBe('Mọi người chốt kịch bản trước thứ 4 nha')
    expect(req.messages.at(-1)!.text).toBe('Mai demo lúc 9h nhé')
    expect(req.messages.some((m) => m.text.includes('không được gửi kèm'))).toBe(false)

    const reply = lastIn('c-general')
    expect(reply.replyToId).toBe(asked.value.id)
    expect(reply.text).toContain('Gợi ý trả lời')
    expect(g.typing.value['c-general']).not.toContain(AI_BOT_ID)
  })

  it('AI lỗi thì trả lời bằng lý do; không hỏi được về tin hệ thống, tin của bot, kênh tắt AI', async () => {
    setup(fakeResponder(async () => Promise.reject(new Error('API Error: 503 Service Unavailable'))))
    const asked = g.sendMessage('g-launch', 'c-general', 'Ai làm slide?')
    if (!asked.ok) throw new Error(asked.error)
    g.askAIAboutMessage(asked.value.id)
    await vi.waitFor(() => expect(lastIn('c-general').authorId).toBe(AI_BOT_ID))
    expect(lastIn('c-general').text).toMatch(/API key/)

    expect(g.canAskAI(lastIn('c-general'))).toBe(false)
    expect(g.askAIAboutMessage(lastIn('c-general').id).ok).toBe(false)
    const rule = g.channelMessages('c-rules').find((m) => !m.system)
    if (rule) expect(g.canAskAI(rule)).toBe(false)
  })
})

describe('Tên gọi mới @Trợ lý nhóm', () => {
  it('gợi ý và nhận ra tên mới, các tên cũ vẫn gọi được', () => {
    expect(AI_TAG).toBe('Trợ lý nhóm')
    for (const tag of ['@Trợ lý nhóm', '@AI TaskFlow', '@Trợ lý AI', '@AI']) {
      expect(`${tag} tóm tắt`.replace(AI_MENTION, '').trim()).toBe('tóm tắt')
      expect(useGroups().splitMentions('g-launch', `${tag} ơi`).find((p) => p.mention)?.text ?? tag).toBe(tag)
    }
  })
})

describe('Tag @AI TaskFlow', () => {
  beforeEach(() => vi.useRealTimers())

  it('gọi được AI bằng @AI TaskFlow, câu hỏi gửi đi đã bỏ trọn tag', async () => {
    setup(fakeResponder(async () => ({ text: 'Có 3 việc đang mở.', plan: null })))
    expect(g.canUseAI('g-launch', 'c-general')).toBe(true)
    expect(g.canUseAI('g-launch', 'c-rules')).toBe(false)
    g.sendMessage('g-launch', 'c-general', '@AI TaskFlow gợi ý cách chia việc tuần này?')
    await vi.waitFor(() => expect(lastIn('c-general').authorId).toBe(AI_BOT_ID))
    expect(calls[0].question).toBe('gợi ý cách chia việc tuần này?')
    expect(g.splitMentions('g-launch', '@AI TaskFlow ơi').filter((p) => p.mention).map((p) => p.text)).toEqual(['@AI TaskFlow'])
  })
})

describe('Câu hỏi dữ kiện trong kênh nhóm trả lời bằng code', () => {
  beforeEach(() => vi.useRealTimers())

  it('đếm và hỏi người làm theo dữ liệu thật của dự án nhóm, không gọi AI', async () => {
    setup(fakeResponder(async () => ({ text: 'AI đoán bừa', plan: null })))
    const { tasks } = useWorkspace()
    const open = tasks.value.filter((t) => t.projectId === 'launch' && t.status !== 'done')
    g.sendMessage('g-launch', 'c-general', '@AI TaskFlow nhóm còn bao nhiêu việc chưa xong?')
    await vi.waitFor(() => expect(lastIn('c-general').authorId).toBe(AI_BOT_ID))
    expect(lastIn('c-general').text).toContain(`Có ${open.length} việc chưa xong`)
    for (const t of open) expect(lastIn('c-general').text).toContain(`TF-${t.key}`)

    const t = open.find((x) => x.assigneeId)!
    g.sendMessage('g-launch', 'c-general', `@AI TaskFlow ai đang làm TF-${t.key}?`)
    await vi.waitFor(() => expect(lastIn('c-general').text).toContain(`TF-${t.key}`))
    expect(lastIn('c-general').text).toContain(g.person(t.assigneeId!).name)
    expect(calls).toHaveLength(0)
  })

  it('việc của dự án khác không lọt vào câu trả lời của nhóm', async () => {
    setup(fakeResponder(async () => ({ text: 'x', plan: null })))
    const { tasks } = useWorkspace()
    const other = tasks.value.find((t) => t.projectId !== 'launch')!
    g.sendMessage('g-launch', 'c-general', `@AI TaskFlow hạn của TF-${other.key} là khi nào?`)
    await vi.waitFor(() => expect(lastIn('c-general').authorId).toBe(AI_BOT_ID))
    expect(lastIn('c-general').text).toContain(`Không có công việc nào mã TF-${other.key}`)
  })
})

describe('Bot AI TaskFlow lưu câu trả lời vào kênh', () => {
  beforeEach(() => vi.useRealTimers())

  it('máy chủ đã lưu thì dùng đúng tin đã lưu (cả nhóm thấy), không gắn nhãn chỉ bạn thấy', async () => {
    const saved = {
      messageId: 987, projectId: 1, channelId: 2, authorId: 'bot-guid', authorUsername: 'AI TaskFlow',
      content: '↪ Về tin của Bạn: “Ai làm slide?”\n- Lan Anh làm slide.', sendAt: '2026-12-17T08:00:00Z', clientRequestId: null,
    }
    setup(fakeResponder(async () => ({ text: '- Lan Anh làm slide.', plan: null, saved })))
    const asked = g.sendMessage('g-launch', 'c-general', 'Ai làm slide?')
    if (!asked.ok) throw new Error(asked.error)
    g.askAIAboutMessage(asked.value.id)
    // Tin đã lưu dùng đúng kênh/thời gian trên máy chủ (id số), tìm theo id
    await vi.waitFor(() => expect(g.channelMessages(String(saved.channelId)).some((m) => m.id === '987')).toBe(true))
    const reply = g.channelMessages(String(saved.channelId)).find((m) => m.id === '987')!
    expect(reply.authorId).toBe(AI_BOT_ID)
    expect(reply.text).toBe(saved.content)
    expect(reply.onlyMe).toBeFalsy()
    expect(reply.at).toBe(saved.sendAt)
  })

  it('chưa lưu được (nhóm cục bộ / chưa cấu hình bot) thì vẫn là tin tạm', async () => {
    setup(fakeResponder(async () => ({ text: 'Ok', plan: null, saved: null })))
    g.sendMessage('g-launch', 'c-general', '@AI TaskFlow chào')
    await vi.waitFor(() => expect(lastIn('c-general').authorId).toBe(AI_BOT_ID))
    expect(lastIn('c-general').id).not.toMatch(/^\d+$/)
    expect(calls[0].projectId).toBeUndefined()
  })
})

describe('Trả lời (Reply) tin của AI', () => {
  beforeEach(() => vi.useRealTimers())

  it('trả lời một tin của AI thì AI tự trả lời lại vào tin đó, có kèm câu trả lời trước', async () => {
    setup(fakeResponder(async (req) => ({ text: req.messages.length ? 'Lần 2' : 'Lần 1', plan: null })))
    g.sendMessage('g-launch', 'c-general', '@AI TaskFlow ai làm slide?')
    await vi.waitFor(() => expect(lastIn('c-general').authorId).toBe(AI_BOT_ID))
    const first = lastIn('c-general')

    // Không có @AI TaskFlow, chỉ bấm Trả lời vào tin của AI
    const mine = g.sendMessage('g-launch', 'c-general', 'Còn phần báo cáo thì sao?', { replyToId: first.id })
    if (!mine.ok) throw new Error(mine.error)
    await vi.waitFor(() => expect(calls).toHaveLength(2))
    const req = calls[1]
    expect(req.question).toBe('Còn phần báo cáo thì sao?')
    expect(req.messages.at(-1)).toMatchObject({ author: 'AI TaskFlow', text: first.text })
    await vi.waitFor(() => expect(lastIn('c-general').authorId).toBe(AI_BOT_ID))
    expect(lastIn('c-general').replyToId).toBe(mine.value.id)
  })

  it('trả lời tin của người khác thì AI không tự trả lời', async () => {
    setup(fakeResponder(async () => ({ text: 'Ok', plan: null })))
    const human = g.channelMessages('c-general').find((m) => m.authorId !== AI_BOT_ID && !m.system)!
    g.sendMessage('g-launch', 'c-general', 'Đồng ý nhé', { replyToId: human.id })
    await new Promise((r) => setTimeout(r, 50))
    expect(calls).toHaveLength(0)
  })
})
