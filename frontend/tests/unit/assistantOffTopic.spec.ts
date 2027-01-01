import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { factAnswer } from '@/features/workspace/assistant/assistantFacts'
import type { Task } from '@/features/workspace/types'

/* Câu không hỏi về công việc từng bị trả lời bằng bảng tổng kết, chỉ vì có chữ "bao nhiêu" hay "hôm nay". */

const task = (key: number, over: Partial<Task> = {}) =>
  ({
    id: `t${key}`, key, title: `Việc ${key}`, status: 'todo', priority: 'medium', due: '2026-12-30',
    assigneeId: 'me', reviewerId: null, projectId: 'p', subtasks: [], ...over,
  }) as Task
const tasks = [task(1), task(2, { status: 'doing' }), task(3, { assigneeId: 'x' })]
const ask = (question: string, today = '2026-12-27') =>
  factAnswer({ question, tasks, projects: [], me: 'me', nameOf: (id) => id, people: [], today })

// Danh sách việc hôm nay / sắp đến hạn tính theo đồng hồ máy
beforeEach(() => void vi.useFakeTimers({ now: new Date(2026, 11, 27, 9) }))
afterEach(() => void vi.useRealTimers())

describe('Trợ lý: hỏi ngày, thứ', () => {
  it.each([
    'nay là ngày bao nhiêu', 'hôn nay là ngày bao nhiêu', 'Hôm nay là ngày bao nhiêu?', 'hôm nay ngày mấy',
    'hôm nay là thứ mấy', 'hôm nay thứ mấy ngày bao nhiêu', 'cho mình hỏi hôm nay là ngày nào vậy', 'thứ mấy rồi nhỉ',
    'hôm nay ngày mấy tháng mấy năm nào',
  ])('hôm nay: %s', (q) => expect(ask(q)).toEqual({ text: 'Hôm nay là Chủ nhật, 27/12/2026.', tasks: [] }))

  it.each([
    ['mai là thứ mấy', 'Ngày mai là thứ Hai, 28/12/2026.'],
    ['ngày mai là ngày bao nhiêu', 'Ngày mai là thứ Hai, 28/12/2026.'],
    ['ngày kia thứ mấy', 'Ngày kia là thứ Ba, 29/12/2026.'],
    ['hôm qua là ngày mấy', 'Hôm qua là thứ Bảy, 26/12/2026.'],
  ])('%s', (q, text) => expect(ask(q)?.text).toBe(text))

  it('sang tháng, sang năm', () => expect(ask('mai là ngày mấy', '2026-12-31')?.text).toBe('Ngày mai là thứ Sáu, 01/01/2027.'))
})

describe('Trợ lý: câu ngoài công việc để AI trả lời', () => {
  it.each([
    '1+1 bằng bao nhiêu', 'giá vàng bao nhiêu', 'còn bao nhiêu ngày nữa đến Tết', 'năm nay là năm bao nhiêu',
    'nhóm có bao nhiêu thành viên', 'hôm nay thời tiết thế nào', 'hôm nay ăn gì', 'đêm nay trời có mưa không',
    'tuần này là tuần mấy', '3 ngày tới trời có mưa không',
  ])('%s', (q) => expect(ask(q)).toBeNull())
})

describe('Trợ lý: câu về công việc vẫn tính bằng dữ liệu', () => {
  it.each([
    ['có bao nhiêu việc', 'Tổng 3 việc'],
    ['tổng cộng bao nhiêu task', 'Tổng 3 việc'],
    ['còn bao nhiêu', 'Có 3 việc chưa xong'],
    ['bao nhiêu cái chưa xong', 'Có 3 việc chưa xong'],
    ['hôm nay', 'Hôm nay bạn nên lo 1 việc'],
    ['hôm nay tôi có gì', 'Hôm nay bạn nên lo 1 việc'],
    ['hôm nay cần làm gì', 'Hôm nay bạn nên lo 1 việc'],
    ['lịch hôm nay', 'Hôm nay bạn nên lo 1 việc'],
    ['hôm nay nhóm có gì', 'Hôm nay nhóm có'],
    ['tuần này có gì', 'Không có việc nào đến hạn trong tuần này'],
    ['3 ngày tới có gì', 'Có 3 việc đến hạn trong 3 ngày tới'],
    ['TF-1 hạn ngày bao nhiêu', 'TF-1 «Việc 1»: hạn 30/12'],
  ])('%s', (q, start) => expect(ask(q)?.text.startsWith(start)).toBe(true))
})
