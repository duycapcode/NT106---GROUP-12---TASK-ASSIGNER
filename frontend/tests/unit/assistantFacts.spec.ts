import { describe, expect, it } from 'vitest'
import { factAnswer } from '@/features/workspace/assistant/assistantFacts'
import { BASE_PROJECTS, createTaskSeed } from '@/features/workspace/tasks/seed'
import { PEOPLE } from '@/features/workspace/groups/data'
import { daysUntil } from '@/features/workspace/tasks/taskFormat'

const me = 'u-me'
const tasks = createTaskSeed(me)
const nameOf = (id: string) => PEOPLE.find((p) => p.id === id)?.name ?? id
const people = PEOPLE.map((p) => ({ id: p.id, name: p.name }))
const ask = (question: string) => factAnswer({ question, tasks, projects: BASE_PROJECTS, me, nameOf, people })
const codes = (question: string) => (ask(question)?.tasks ?? []).map((t) => t.code).sort()
const open = tasks.filter((t) => t.status !== 'done')
const tf = (list: typeof tasks) => list.map((t) => `TF-${t.key}`).sort()

describe('Trợ lý: câu hỏi dữ kiện trả lời bằng code', () => {
  it('tóm tắt tình hình: đếm đúng theo trạng thái (trước đây đi qua AI và bị gọi sai trạng thái)', () => {
    const n = (st: string) => open.filter((t) => t.status === st).length
    const text = ask('Tóm tắt tình hình các việc')!.text
    expect(text).toContain(`Còn ${open.length} việc chưa xong: ${n('doing')} đang làm, ${n('review')} chờ duyệt, ${n('todo')} cần làm`)
    expect(codes('Tóm tắt tình hình các việc đang làm')).toEqual(tf(open.filter((t) => t.status === 'doing')))
    // "tóm tắt" không nói về việc, hoặc xin gợi ý: vẫn để AI
    expect(ask('Tóm tắt cuộc trò chuyện')).toBeNull()
    expect(ask('Gợi ý cách tóm tắt tình hình công việc')).toBeNull()
  })

  it('việc chờ duyệt kèm người duyệt thật (AI không có thông tin này nên hay đoán)', () => {
    const review = tasks.filter((t) => t.status === 'review')
    const a = ask('Việc nào đang chờ duyệt và ai cần duyệt?')!
    expect(a.tasks.map((t) => t.code).sort()).toEqual(tf(review))
    for (const t of review) expect(a.text).toContain(`TF-${t.key}: ${t.reviewerId ? nameOf(t.reviewerId) : 'chưa chỉ định'}`)
  })

  it('việc trễ hạn chỉ gồm việc đã quá hạn (không lẫn việc hạn hôm nay)', () => {
    expect(codes('Việc nào đang trễ hạn?')).toEqual(tf(open.filter((t) => daysUntil(t.due) < 0)))
  })

  it('việc hạn hôm nay chỉ gồm việc hạn đúng hôm nay', () => {
    expect(codes('Hôm nay tôi có việc gì đến hạn?')).toEqual(
      tf(open.filter((t) => t.assigneeId === me && daysUntil(t.due) === 0)),
    )
  })

  it('đếm đúng: việc của tôi chưa xong, đã hoàn tất, dự án', () => {
    const mine = open.filter((t) => t.assigneeId === me).length
    expect(ask('Tôi còn bao nhiêu việc chưa xong?')?.text).toContain(`Có ${mine} việc của bạn`)
    const done = tasks.filter((t) => t.status === 'done').length
    expect(ask('Đã hoàn tất bao nhiêu việc?')?.text).toContain(`${done}/${tasks.length}`)
    const nt = open.filter((t) => t.projectId === 'nt106').length
    expect(ask('Dự án Đồ án NT106 còn mấy việc chưa xong?')?.text).toContain(`Có ${nt} việc chưa xong trong dự án Đồ án NT106`)
  })

  it('hỏi về một mã việc: hạn, người làm, trạng thái lấy từ dữ liệu', () => {
    const t = tasks.find((x) => x.key === 157)!
    expect(ask('Hạn của TF-157 là ngày nào?')?.text).toMatch(/hạn \d{2}\/\d{2}/)
    expect(ask('Ai đang làm TF-157?')?.text).toContain(nameOf(t.assigneeId!))
    expect(ask('TF-128 đang ở trạng thái nào?')?.text).toContain('Chờ duyệt')
    expect(ask('TF-999 hạn khi nào?')?.text).toContain('Không có công việc nào mã TF-999')
  })

  it('việc của một người được nhắc tên', () => {
    const huy = PEOPLE.find((p) => p.name === 'Huy Nguyễn')!
    expect(codes('Huy Nguyễn đang làm những việc gì?')).toEqual(tf(open.filter((t) => t.assigneeId === huy.id)))
    const khoa = PEOPLE.find((p) => p.name === 'Minh Khoa')!
    expect(codes('Minh Khoa có việc nào sắp đến hạn không?')).toEqual(
      tf(open.filter((t) => t.assigneeId === khoa.id && daysUntil(t.due) <= 3)),
    )
  })

  it('việc đang làm và việc hạn gần nhất', () => {
    expect(codes('Việc nào đang làm?')).toEqual(tf(open.filter((t) => t.status === 'doing')))
    const first = [...open].sort((x, y) => x.due.localeCompare(y.due))[0]
    expect(codes('Việc nào hạn gần nhất?')).toEqual(tf(open.filter((t) => t.due === first.due)))
  })

  it('câu xin gợi ý thì để AI trả lời', () => {
    expect(ask('Gợi ý cách chia nhỏ TF-160')).toBeNull()
    expect(ask('Làm sao để kịp hạn tuần này?')).toBeNull()
    expect(ask('Viết lời nhắn nhắc Huy nộp bài')).toBeNull()
  })
})
