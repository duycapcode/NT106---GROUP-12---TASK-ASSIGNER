import { describe, expect, it, vi } from 'vitest'
import { factAnswer } from '@/features/workspace/assistant/assistantFacts'
import { buildContext } from '@/features/workspace/assistant/assistantBrain'
import { checkAnswer } from '@/features/workspace/assistant/answerCheck'
import type { Task } from '@/features/workspace/types'

// Thứ Tư 23/12/2026, đúng dữ liệu nhóm "test public" khi phát hiện lỗi
vi.useFakeTimers({ now: new Date('2026-12-23T03:00:00Z') })
const today = '2026-12-23'
const task = (key: number, due: string, assigneeId: string) =>
  ({ id: String(key), key, title: `Việc ${key}`, projectId: '12', status: 'todo', priority: 'medium', due, assigneeId, reviewerId: null, subtasks: [] }) as unknown as Task
const tasks = [task(30, '2026-12-27', 'me'), task(32, '2027-01-03', 'vua'), task(38, '2026-12-24', 'me'), task(40, '2026-12-25', 'vua')]
const ask = (question: string) =>
  factAnswer({ question, tasks, projects: [], me: 'me', nameOf: (id) => id, people: [], today })!
const codes = (q: string) => ask(q).tasks.map((t) => t.code)

describe('hỏi về nhóm, về mình, về tuần này', () => {
  it.each(['hôm nay nhóm có gì', 'hôm nay nhóm mình có gì'])('cả nhóm: %s', (q) => {
    expect(codes(q)).toEqual(['TF-38', 'TF-40'])
    expect(ask(q).text).toContain('còn 2 việc khác hạn xa hơn')
  })
  it('nhóm nên làm gì trước', () => expect(codes('nhóm nên làm gì trước')).toEqual(['TF-38', 'TF-40', 'TF-30', 'TF-32']))
  it('có việc đang làm vẫn không giấu việc sắp đến hạn', () => {
    const doing = tasks.map((t) => (t.key === 30 ? { ...t, status: 'doing' as const } : t))
    const a = factAnswer({ question: 'hôm nay nhóm có gì', tasks: doing, projects: [], me: 'me', nameOf: (id) => id, people: [], today })!
    expect(a.tasks.map((t) => t.code)).toEqual(['TF-30', 'TF-38', 'TF-40'])
  })
  it('ghi tên người làm từng việc', () => expect(ask('hôm nay nhóm có gì').tasks.map((t) => t.note)).toEqual(['Bạn', 'vua']))
  it.each(['hôm nay tôi có gì', 'hôm nay tôi có gì trong nhóm'])('của tôi: %s', (q) => expect(codes(q)).toEqual(['TF-38', 'TF-30']))
  it('việc của tôi sắp đến hạn không lẫn việc người khác', () => expect(codes('việc của tôi sắp đến hạn')).toEqual(['TF-38']))
  it('tuần này tính tới hết Chủ nhật', () => {
    expect(codes('tuần này nhóm có gì')).toEqual(['TF-38', 'TF-40', 'TF-30'])
    expect(codes('tuần này tôi có gì')).toEqual(['TF-38', 'TF-30'])
  })
})

describe('kế hoạch tuần không xếp sai tuần', () => {
  it('dữ liệu gửi AI ghi rõ tuần này / tuần sau', () => {
    const c = buildContext(tasks, [], 'me', { today })
    expect(c).toContain('còn 4 ngày, trong tuần này (hạn 27/12)')
    expect(c).toContain('còn 11 ngày, tuần sau (hạn 03/01)')
  })
  it.each([
    ['Sau đó mới làm TF-30 vào tuần tới.', 1],
    ['Làm TF-30 trong tuần này, đừng để sang tuần sau.', 0],
    ['Làm TF-32 vào tuần sau.', 0],
  ])('soát: %s', (answer, n) =>
    expect(checkAnswer({
      question: 'Lên kế hoạch tuần này', answer, people: [], today: '23/12', toSunday: 4,
      tasks: [{ code: 30, due: '27/12', assignee: null }, { code: 32, due: '03/01', assignee: null }],
    })).toHaveLength(n))
})
