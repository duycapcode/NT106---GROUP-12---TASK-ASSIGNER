import { describe, expect, it } from 'vitest'
import {
  CONTEXT_MAX_TASKS,
  buildContext,
  greet,
  needsTeam,
  quickAnswer,
  segment,
} from '@/features/workspace/assistant/assistantBrain'
import { HISTORY_TURNS, matchQuick, toTurns, type AssistantMessage } from '@/features/workspace/assistant/useAssistant'
import { dayFromToday } from '@/features/workspace/tasks/taskFormat'
import type { Project, Task } from '@/features/workspace/types'

const ME = 'me'
let seq = 0

function task(p: Partial<Task> & { dueIn?: number } = {}): Task {
  seq++
  const { dueIn = 5, ...rest } = p
  return {
    id: `t-${seq}`,
    key: 100 + seq,
    title: `Việc ${seq}`,
    description: '',
    projectId: 'p1',
    status: 'todo',
    priority: 'medium',
    due: dayFromToday(dueIn),
    labels: [],
    assigneeId: ME,
    reviewerId: null,
    subtasks: [],
    comments: [],
    activity: [],
    createdAt: new Date().toISOString(),
    completedAt: null,
    order: seq,
    ...rest,
  }
}

const PROJECTS: Project[] = [{ id: 'p1', name: 'Ra mắt sản phẩm', color: '#000', code: 'RS', groupId: null }]

describe('Trợ lý: câu trả lời nhanh', () => {
  it('việc trễ hạn: chỉ việc chưa xong đã quá hạn, gấp nhất trước, đếm riêng việc của tôi', () => {
    const a = task({ dueIn: -1 })
    const b = task({ dueIn: -3, assigneeId: 'other' })
    const done = task({ dueIn: -5, status: 'done' })
    const future = task({ dueIn: 2 })
    const r = quickAnswer('overdue', [a, b, done, future], ME)
    expect(r.text).toBe('Có 2 việc đã quá hạn, trong đó 1 việc của bạn.')
    expect(r.tasks.map((t) => t.id)).toEqual([b.id, a.id])
    expect(r.tasks[0]).toMatchObject({ code: `TF-${b.key}`, tone: 'overdue', due: 'Quá hạn 3 ngày' })
  })

  it('không có việc trễ thì báo tin tốt, không có danh sách', () => {
    const r = quickAnswer('overdue', [task({ dueIn: 1 })], ME)
    expect(r.tasks).toEqual([])
    expect(r.text).toMatch(/Không có việc nào quá hạn/)
  })

  it('sắp đến hạn: từ hôm nay đến 3 ngày tới, không gồm việc đã trễ hoặc đã xong', () => {
    const today = task({ dueIn: 0 })
    const in3 = task({ dueIn: 3 })
    const in4 = task({ dueIn: 4 })
    const late = task({ dueIn: -1 })
    const done = task({ dueIn: 1, status: 'done' })
    const r = quickAnswer('soon', [in3, today, in4, late, done], ME)
    expect(r.tasks.map((t) => t.id)).toEqual([today.id, in3.id])
  })

  it('việc hôm nay của tôi: trễ/đến hạn trước, rồi việc đang làm; bỏ việc người khác', () => {
    const doing = task({ dueIn: 6, status: 'doing' })
    const dueToday = task({ dueIn: 0 })
    const late = task({ dueIn: -2, priority: 'high' })
    const other = task({ dueIn: -1, assigneeId: 'other' })
    const later = task({ dueIn: 9 })
    const r = quickAnswer('today', [doing, dueToday, late, other, later], ME)
    expect(r.tasks.map((t) => t.id)).toEqual([late.id, dueToday.id, doing.id])
    expect(r.text).toMatch(/2 việc trễ hạn hoặc đến hạn hôm nay và 1 việc đang làm/)
  })

  it('việc hôm nay: không có gì gấp thì gợi ý 3 việc gần hạn nhất', () => {
    const list = [task({ dueIn: 9 }), task({ dueIn: 5 }), task({ dueIn: 7 }), task({ dueIn: 8 })]
    const r = quickAnswer('today', list, ME)
    expect(r.text).toMatch(/không có việc nào gấp/)
    expect(r.tasks.map((t) => t.id)).toEqual([list[1].id, list[2].id, list[3].id])
  })

  it('việc hôm nay: chưa được giao việc nào', () => {
    expect(quickAnswer('today', [task({ assigneeId: 'other' })], ME).text).toBe('Bạn chưa được giao việc nào đang mở.')
  })

  it('tóm tắt tiến độ: đếm đúng theo trạng thái và phần trăm hoàn tất', () => {
    const list = [
      task({ status: 'done' }),
      task({ status: 'done' }),
      task({ status: 'doing' }),
      task({ status: 'review', dueIn: -1 }),
    ]
    const r = quickAnswer('progress', list, ME)
    expect(r.text).toContain('Tổng 4 việc, đã xong 2 (50%).')
    expect(r.text).toContain('Đang làm: 1')
    expect(r.text).toContain('Chờ duyệt: 1')
    expect(r.text).toContain('Quá hạn: 1')
    expect(r.text).toContain('Việc của bạn đang mở: 2')
  })

  it('nên làm gì trước: việc của tôi và việc chờ tôi duyệt, gấp nhất trước, kèm lý do', () => {
    const later = task({ dueIn: 6 })
    const todayHigh = task({ dueIn: 0, priority: 'high', status: 'doing' })
    const review = task({ dueIn: -1, assigneeId: 'other', reviewerId: ME, status: 'review' })
    const othersLate = task({ dueIn: -4, assigneeId: 'other' })
    const done = task({ dueIn: -9, status: 'done' })
    const r = quickAnswer('first', [later, todayHigh, review, othersLate, done], ME)
    expect(r.tasks.map((t) => t.id)).toEqual([review.id, todayHigh.id, later.id])
    expect(r.text).toMatch(new RegExp(`^Bạn nên bắt đầu với TF-${review.key} \\(đã trễ 1 ngày, chờ bạn duyệt\\)`))
    expect(r.tasks[1].note).toBe('Ưu tiên cao · đang làm dở')
    expect(r.tasks[2].note).toBeUndefined()
  })

  it('nên làm gì trước: không có việc nào', () => {
    expect(quickAnswer('first', [task({ assigneeId: 'other' })], ME).tasks).toEqual([])
  })

  it('nguy cơ trễ hạn: chỉ việc của tôi đáng lo, nêu lý do, đếm thêm việc trễ của nhóm', () => {
    const late = task({ dueIn: -2 })
    const notStarted = task({ dueIn: 2, status: 'todo' })
    const halfway = task({
      dueIn: 3,
      status: 'doing',
      subtasks: [
        { id: 'a', title: 'a', done: true },
        { id: 'b', title: 'b', done: false },
        { id: 'c', title: 'c', done: false },
      ],
    })
    const fine = task({ dueIn: 2, status: 'doing' })
    const far = task({ dueIn: 9, status: 'todo' })
    const teamLate = task({ dueIn: 0, assigneeId: 'other' })
    const r = quickAnswer('risk', [far, fine, halfway, notStarted, late, teamLate], ME)
    expect(r.tasks.map((t) => [t.id, t.note])).toEqual([
      [late.id, 'Cần xử lý ngay'],
      [notStarted.id, 'Còn 2 ngày mà chưa bắt đầu'],
      [halfway.id, 'Còn 3 ngày, việc con mới xong 1/3'],
    ])
    expect(r.text).toBe('Có 3 việc của bạn có nguy cơ trễ hạn.\nTrong nhóm còn 1 việc của người khác đã trễ hoặc hạn hôm nay.')
  })

  it('nguy cơ trễ hạn: không có gì đáng lo', () => {
    const r = quickAnswer('risk', [task({ dueIn: 2, status: 'doing' }), task({ dueIn: 8 })], ME)
    expect(r.tasks).toEqual([])
    expect(r.text).toMatch(/^Không có việc nào của bạn có nguy cơ trễ hạn/)
  })

  it('danh sách dài chỉ hiện 8 việc gấp nhất', () => {
    const list = Array.from({ length: 11 }, (_, i) => task({ dueIn: -1 - i }))
    const r = quickAnswer('overdue', list, ME)
    expect(r.tasks).toHaveLength(8)
    expect(r.text).toMatch(/hiện 8 việc gấp nhất/)
  })
})

describe('Trợ lý: lời chào', () => {
  it('nêu số việc trễ và sắp hạn của tôi', () => {
    const g = greet([task({ dueIn: -1 }), task({ dueIn: 1 }), task({ dueIn: 2 }), task({ dueIn: -1, assigneeId: 'x' })], ME, 'Nhân')
    expect(g.myOverdue).toBe(1)
    expect(g.text).toMatch(/^Chào Nhân!/)
    expect(g.text).toContain('1 việc trễ hạn và 2 việc sắp đến hạn')
  })

  it('không có việc gấp', () => {
    const g = greet([task({ dueIn: 10 })], ME, '')
    expect(g.myOverdue).toBe(0)
    expect(g.text).toMatch(/^Chào bạn!/)
    expect(g.text).toContain('không có việc nào trễ hay sắp đến hạn')
  })
})

describe('Trợ lý: dữ liệu gửi cho AI', () => {
  it('tách việc của tôi, việc chờ tôi duyệt và việc người khác; ghi rõ tình trạng hạn; bỏ việc đã xong', () => {
    const late = task({ title: 'Sửa lỗi đăng nhập', dueIn: -2, priority: 'high', subtasks: [{ id: 's', title: 'x', done: true }] })
    const today = task({ title: 'Ôn tập', dueIn: 0 })
    const other = task({ title: 'Viết tài liệu', dueIn: -1, assigneeId: 'other', status: 'doing' })
    const toReview = task({ title: 'Duyệt thiết kế', dueIn: 1, assigneeId: 'other', reviewerId: ME, status: 'review' })
    const done = task({ title: 'Đã xong rồi', status: 'done' })
    const ctx = buildContext([other, today, late, toReview, done], PROJECTS, ME)

    expect(ctx).toMatch(/^Tổng: 5 việc, 1 đã hoàn tất, 4 đang mở, 2 quá hạn, 2 đến hạn trong 3 ngày\. Việc của tôi đang mở: 2\./)
    expect(ctx).toContain(`- TF-${late.key} | Sửa lỗi đăng nhập | ĐÃ TRỄ 2 ngày (hạn `)
    expect(ctx).toContain('| Cần làm | Ưu tiên cao | Ra mắt sản phẩm | việc con 1/1')
    expect(ctx).toContain(`- TF-${today.key} | Ôn tập | HẠN HÔM NAY`)
    expect(ctx).not.toContain('Đã xong rồi')

    const mineAt = ctx.indexOf('VIỆC CỦA TÔI (2')
    const reviewAt = ctx.indexOf('VIỆC CHỜ TÔI DUYỆT (1)')
    const othersAt = ctx.indexOf('VIỆC CỦA NGƯỜI KHÁC')
    expect(mineAt).toBeGreaterThan(0)
    expect(ctx.indexOf(`TF-${late.key}`)).toBeGreaterThan(mineAt)
    expect(ctx.indexOf(`TF-${late.key}`)).toBeLessThan(ctx.indexOf(`TF-${today.key}`))
    expect(ctx.indexOf(`TF-${toReview.key}`)).toBeGreaterThan(reviewAt)
    // Việc người khác đã trễ vẫn nằm ở mục người khác, sau việc của tôi
    expect(ctx.indexOf(`TF-${other.key}`)).toBeGreaterThan(othersAt)
    expect(othersAt).toBeGreaterThan(reviewAt)
  })

  it('giới hạn số việc để AI đọc nhanh, luôn giữ đủ việc của tôi', () => {
    const own = Array.from({ length: 4 }, (_, i) => task({ dueIn: 20 + i }))
    const others = Array.from({ length: CONTEXT_MAX_TASKS + 1 }, (_, i) => task({ dueIn: i, assigneeId: 'other' }))
    const ctx = buildContext([...others, ...own], PROJECTS, ME)
    expect(ctx.split('\n').filter((l) => l.startsWith('- TF-'))).toHaveLength(CONTEXT_MAX_TASKS)
    for (const t of own) expect(ctx).toContain(`TF-${t.key} |`)
    expect(ctx).toContain('(và 5 việc khác hạn xa hơn)')
  })

  it('câu hỏi không nhắc tới nhóm thì chỉ gửi số lượng việc của người khác', () => {
    const own = task({ title: 'Việc của tôi' })
    const other = task({ title: 'Việc bạn khác', assigneeId: 'other' })
    const ctx = buildContext([own, other], PROJECTS, ME, { includeTeam: false })
    expect(ctx).toContain('Việc của tôi')
    expect(ctx).not.toContain('Việc bạn khác')
    expect(ctx).toContain('VIỆC CỦA NGƯỜI KHÁC TRONG NHÓM: 1 việc đang mở (không gửi chi tiết).')
  })

  it('nhận ra câu hỏi cần tới việc của nhóm', () => {
    const other = task({ assigneeId: 'other' })
    const own = task()
    const all = [other, own]
    expect(needsTeam('Cả nhóm đang làm tới đâu?', all, ME)).toBe(true)
    expect(needsTeam('Ai đang làm phần đăng nhập?', all, ME)).toBe(true)
    expect(needsTeam(`TF-${other.key} của ai vậy?`, all, ME)).toBe(true)
    expect(needsTeam(`Chia nhỏ TF-${other.key} giúp tôi`, all, ME)).toBe(true)
    expect(needsTeam(`Chia nhỏ TF-${own.key} giúp tôi`, all, ME)).toBe(false)
    expect(needsTeam('Tôi nên làm gì tuần này?', all, ME)).toBe(false)
  })
})

describe('Trợ lý: câu gõ tay trùng câu hỏi nhanh', () => {
  it('trả lời bằng code, không cần AI', () => {
    expect(matchQuick('tôi nên làm việc nào trước')).toBe('first')
    expect(matchQuick('  Việc nào có nguy cơ trễ hạn ?? ')).toBe('risk')
    expect(matchQuick('Việc trễ hạn')).toBe('overdue')
    expect(matchQuick('Tôi nên làm việc nào trước khi đi chơi?')).toBeNull()
  })
})

describe('Trợ lý: lịch sử gửi cho AI', () => {
  const m = (id: number, role: 'user' | 'bot', kind: AssistantMessage['kind'], text: string, extra = {}) =>
    ({ id, role, kind, text, ...extra }) as AssistantMessage

  it('bỏ lời chào và tin lỗi, kèm mã việc của câu trả lời nhanh, lượt đầu là của người dùng', () => {
    const turns = toTurns([
      m(1, 'bot', 'greeting', 'Chào!'),
      m(2, 'user', 'user', 'Việc trễ hạn'),
      m(3, 'bot', 'quick', 'Có 1 việc.', { tasks: [{ id: 'a', code: 'TF-1', title: 'Sửa lỗi', due: '', tone: 'overdue' }] }),
      m(4, 'user', 'user', 'Hỏi gì đó'),
      m(5, 'bot', 'error', 'Không kết nối được AI.'),
      m(6, 'user', 'user', 'Nên làm gì trước?'),
    ])
    expect(turns).toEqual([
      { role: 'user', content: 'Việc trễ hạn' },
      { role: 'assistant', content: 'Có 1 việc.\nTF-1 Sửa lỗi' },
      { role: 'user', content: 'Hỏi gì đó' },
      { role: 'user', content: 'Nên làm gì trước?' },
    ])
  })

  it(`chỉ giữ ${HISTORY_TURNS} lượt gần nhất`, () => {
    const list = Array.from({ length: 10 }, (_, i) => m(i, i % 2 ? 'bot' : 'user', i % 2 ? 'ai' : 'user', `t${i}`))
    const turns = toTurns(list)
    expect(turns.length).toBeLessThanOrEqual(HISTORY_TURNS)
    expect(turns[0].role).toBe('user')
    expect(turns.at(-1)?.content).toBe('t9')
  })
})

describe('Trợ lý: hiển thị câu trả lời của AI', () => {
  const exists = (code: string) => code === 'TF-128'

  it('tách chữ đậm và mã việc có thật thành liên kết', () => {
    expect(segment('Làm **TF-128** trước, rồi TF-999.', exists)).toEqual([
      { kind: 'text', text: 'Làm ' },
      { kind: 'task', code: 'TF-128' },
      { kind: 'text', text: ' trước, rồi ' },
      { kind: 'text', text: 'TF-999' },
      { kind: 'text', text: '.' },
    ])
  })

  it('chữ nghiêng *...* bỏ dấu sao, vẫn nhận mã việc bên trong; dấu * lẻ giữ nguyên', () => {
    expect(segment('*Lưu ý: làm TF-128.* Xong', exists)).toEqual([
      { kind: 'text', text: 'Lưu ý: làm ' },
      { kind: 'task', code: 'TF-128' },
      { kind: 'text', text: '.' },
      { kind: 'text', text: ' Xong' },
    ])
    expect(segment('2 * 3 = 6', exists)).toEqual([{ kind: 'text', text: '2 * 3 = 6' }])
  })

  it('chữ đậm thường giữ nguyên, không sinh HTML', () => {
    expect(segment('**Lưu ý:** <b>x</b>', exists)).toEqual([
      { kind: 'bold', text: 'Lưu ý:' },
      { kind: 'text', text: ' <b>x</b>' },
    ])
  })
})
