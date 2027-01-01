import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { factAnswer } from '@/features/workspace/assistant/assistantFacts'
import { wrongWeekdays } from '@/features/workspace/assistant/answerCheck'
import type { Task } from '@/features/workspace/types'

/* Hỏi việc theo ngày: trước đây "7 ngày tới" chỉ xét 3 ngày, "có bao nhiêu việc hạn ngày mai" trả bảng tổng kết. */

const task = (key: number, due: string, over: Partial<Task> = {}) =>
  ({
    id: `t${key}`, key, title: `Việc ${key}`, status: 'todo', priority: 'medium', due,
    assigneeId: 'me', reviewerId: null, projectId: 'p', subtasks: [], ...over,
  }) as Task
// Hôm nay thứ Hai 28/12/2026
const tasks = [
  task(1, '2026-12-25'), task(2, '2026-12-29'), task(3, '2026-12-30', { assigneeId: 'huy' }), task(4, '2027-01-03', { status: 'doing' }),
  task(5, '2027-01-07', { priority: 'high' }), task(6, '2027-01-20'), task(7, '2026-12-29', { status: 'done' }),
]
const ask = (question: string) =>
  factAnswer({ question, tasks, projects: [], me: 'me', nameOf: (id) => id, people: [{ id: 'huy', name: 'Quang Huy' }], today: '2026-12-28' })
const codes = (q: string) => ask(q)?.tasks.map((t) => t.code.slice(3)).join(',')

beforeEach(() => void vi.useFakeTimers({ now: new Date(2026, 11, 28, 9) }))
afterEach(() => void vi.useRealTimers())

describe('Trợ lý: việc theo ngày', () => {
  it.each([
    ['mai có việc gì', 'Có 1 việc đến hạn ngày mai (thứ Ba, 29/12):', '2'],
    ['ngày mai có gì không', 'Có 1 việc đến hạn ngày mai', '2'],
    ['có bao nhiêu việc hạn ngày mai', 'Có 1 việc đến hạn ngày mai', '2'],
    ['ngày kia có việc gì', 'Có 1 việc đến hạn ngày kia (thứ Tư, 30/12):', '3'],
    ['việc nào hạn 30/12', 'Có 1 việc đến hạn thứ Tư, 30/12:', '3'],
    ['ngày 20 có việc gì', 'Có 1 việc đến hạn thứ Tư, 20/01:', '6'],
    ['ngày 20 tháng 1 có việc gì', 'Có 1 việc đến hạn thứ Tư, 20/01:', '6'],
    ['7 ngày tới có việc gì', 'Có 3 việc đến hạn trong 7 ngày tới', '2,3,4'],
    ['trong 2 tuần nữa có những việc gì', 'Có 4 việc đến hạn trong 2 tuần tới', '2,3,4,5'],
    ['tuần này có bao nhiêu việc', 'Có 3 việc đến hạn trong tuần này', '2,3,4'],
    ['tuần sau có việc gì', 'Có 1 việc đến hạn trong tuần sau (04/01 – 10/01):', '5'],
    ['tuần trước có việc gì chưa xong', 'Có 1 việc đến hạn trong tuần trước (21/12 – 27/12):', '1'],
    ['tháng sau có bao nhiêu việc', 'Có 3 việc đến hạn trong tháng sau (01/01 – 31/01):', '4,5,6'],
    ['tháng 1 có việc gì', 'Có 3 việc đến hạn trong tháng 01/2027:', '4,5,6'],
    ['cuối tuần có việc gì', 'Có 1 việc đến hạn trong cuối tuần này (02/01 – 03/01):', '4'],
    ['thứ 5 tuần sau có gì', 'Có 1 việc đến hạn thứ Năm, 07/01:', '5'],
    ['việc hạn trước 5/1', 'Có 4 việc đến hạn trước thứ Ba, 05/01:', '1,2,3,4'],
    ['việc nào hạn sau 5/1', 'Có 2 việc đến hạn sau thứ Ba, 05/01:', '5,6'],
    ['từ 29/12 đến 5/1 có việc gì', 'Có 3 việc đến hạn từ 29/12 đến 05/01:', '2,3,4'],
    ['7 ngày tới tôi có việc gì', 'Có 2 việc của bạn đến hạn', '2,4'],
    ['tuần này Huy có việc gì', 'Có 1 việc của Quang Huy đến hạn', '3'],
    ['tháng sau có việc ưu tiên cao nào', 'Có 1 việc đến hạn', '5'],
    ['hôm qua có việc gì đến hạn', 'Không có việc nào đến hạn hôm qua (Chủ nhật, 27/12). Việc gần hạn nhất:', '2'],
    ['TF-3 hạn thứ mấy', 'TF-3 «Việc 3»: hạn 30/12 (còn 2 ngày); rơi vào thứ Tư, 30/12', '3'],
  ])('%s', (q, start, keys) => {
    expect(ask(q)?.text.slice(0, start.length)).toBe(start)
    expect(codes(q)).toBe(keys)
  })

  it.each([
    'hôm nay là ngày bao nhiêu âm lịch', 'ngày 20/1 là thứ mấy', 'thứ 6 tuần sau là ngày mấy', 'còn bao nhiêu ngày nữa đến hạn 30/12',
    'mai có mưa không', 'tuần sau có ngày lễ gì', 'tuần này từ ngày nào đến ngày nào', 'tháng 2 có bao nhiêu ngày',
    'nếu bắt đầu từ 4/1 và làm trong 10 ngày làm việc thì xong ngày nào',
  ])('để AI trả lời: %s', (q) => expect(ask(q)).toBeNull())

  it.each(['việc nào quá hạn', 'hôm nay nên làm gì trước', 'tuần này đã xong bao nhiêu việc'])('không coi là lọc theo ngày: %s', (q) =>
    expect(ask(q)?.text).not.toMatch(/đến hạn (trong|ngày|thứ)/))
})

describe('Soát thứ trong câu trả lời của AI', () => {
  const check = (a: string) => wrongWeekdays(a, '28/12', 6, 2026)
  it.each(['Trung thu là thứ Tư, 15/09/2027.', 'Trung thu là thứ Tư, 15/09.', 'Quốc khánh 1945 là Chủ nhật, 02/09/1945.', 'Mai là thứ Ba 29/12.'])(
    'đúng: %s', (a) => expect(check(a)).toEqual([]))
  it.each(['Trung thu là thứ Năm, 15/09/2027.', 'Mai là thứ Tư 29/12.', 'thứ Năm, 02/09/1945'])('sai: %s', (a) => expect(check(a)).toHaveLength(1))
})
