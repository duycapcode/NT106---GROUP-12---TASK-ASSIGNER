import { describe, expect, it } from 'vitest'
import { checkAnswer, peopleIn, type CheckTask } from '@/features/workspace/assistant/answerCheck'
import { factAnswer } from '@/features/workspace/assistant/assistantFacts'
import { BASE_PROJECTS, createTaskSeed } from '@/features/workspace/tasks/seed'
import { PEOPLE } from '@/features/workspace/groups/data'

// Việc nhóm Đồ án NT106 đúng như dữ liệu đã gửi cho AI khi đo
const tasks: CheckTask[] = [
  { code: 159, title: 'Vẽ sơ đồ kiến trúc hệ thống', due: '18/12', assignee: 'Minh Khoa' },
  { code: 157, title: 'Xây dựng server chat TCP', due: '19/12', assignee: 'Huy Nguyễn' },
  { code: 162, title: 'Kiểm thử kết nối socket', due: '21/12', assignee: 'Minh Khoa' },
  { code: 158, title: 'Đồng bộ dữ liệu thời gian thực', due: '22/12', assignee: 'Khách' },
  { code: 160, title: 'Viết báo cáo chương 1', due: '23/12', assignee: 'Khách' },
  { code: 161, title: 'Kịch bản demo cuối kỳ', due: '26/12', assignee: 'Anh Minh', reviewer: 'Huy Nguyễn' },
  { code: 140, title: 'Lập kế hoạch đợt làm việc', due: '22/12', assignee: 'Khách' },
]
const people = ['Minh Khoa', 'Huy Nguyễn', 'Khách', 'Anh Minh']
const check = (question: string, answer: string) => checkAnswer({ question, answer, tasks, people, today: '17/12' })

describe('Soát câu trả lời của AI', () => {
  it('bắt lỗi nhầm người đã gặp khi đo: việc của Minh Khoa bị kể là của Anh Minh', () => {
    const issues = check(
      'Anh Minh phụ trách việc gì?',
      'Anh Minh phụ trách vẽ sơ đồ kiến trúc hệ thống và kịch bản demo cuối kỳ. Anh đang làm TF-159 với hạn chót ngày mai và TF-161 còn 9 ngày nữa.',
    )
    expect(issues).toEqual(['TF-159 không phải việc của Anh Minh (người làm: Minh Khoa)'])
  })

  it('bắt cả khi AI nhắc việc bằng tên thay vì mã (lỗi gặp khi chạy AI thật)', () => {
    const issues = check(
      'Anh Minh phụ trách việc gì?',
      'Anh Minh phụ trách vẽ sơ đồ kiến trúc, kiểm thử kết nối socket và kịch bản demo cuối kỳ.',
    )
    expect(issues).toEqual([
      'TF-159 không phải việc của Anh Minh (người làm: Minh Khoa)',
      'TF-162 không phải việc của Anh Minh (người làm: Minh Khoa)',
    ])
    // Cụm chung "lập kế hoạch" không bị hiểu là việc "Lập kế hoạch đợt làm việc"
    expect(check('Anh Minh phụ trách việc gì?', 'Anh Minh làm TF-161. Gõ "@AI TaskFlow lập kế hoạch" để chia việc.')).toEqual([])
  })

  it('bắt mã việc bịa, ngày sai và người không liên quan', () => {
    expect(check('Việc nào gấp?', 'TF-999 cần làm ngay.')).toContain('TF-999 không có trong dữ liệu công việc')
    expect(check('Hạn TF-157?', 'TF-157 có hạn 20/12.')).toContain('hạn của TF-157 là 19/12, không phải 20/12')
    expect(check('Việc nào đang làm?', 'TF-157 do Minh Khoa làm.')).toContain('Minh Khoa không làm TF-157 (người làm: Huy Nguyễn)')
  })

  it('câu trả lời đúng thì không báo lỗi (kể cả người duyệt, hôm nay, mã người dùng tự hỏi)', () => {
    expect(check('Ai đang làm TF-157?', 'TF-157 do Huy Nguyễn thực hiện, hạn 19/12.')).toEqual([])
    expect(check('TF-161 ai duyệt?', 'TF-161 của Anh Minh, Huy Nguyễn duyệt; hôm nay 17/12.')).toEqual([])
    expect(check('TF-999 hạn khi nào?', 'Không có việc TF-999 trong dữ liệu.')).toEqual([])
    expect(check('Minh Khoa làm gì?', '- TF-159 hạn 18/12\n- TF-162 hạn 21/12')).toEqual([])
  })

  it('"mình" không bị hiểu là Anh Minh', () => {
    expect(peopleIn('Việc của mình sắp đến hạn là gì?', people)).toEqual([])
    expect(peopleIn('Minh đang làm gì?', people)).toEqual(['Anh Minh'])
    expect(peopleIn('huy nguyen lam gi', people)).toEqual(['Huy Nguyễn'])
    expect(check('Mình nên làm gì?', 'Mình gợi ý làm TF-157 trước (hạn 19/12).')).toEqual([])
  })

  it('trợ lý: hỏi "việc của mình" không trả lời nhầm sang Anh Minh', () => {
    const me = 'u-me'
    const a = factAnswer({
      question: 'Việc của mình sắp đến hạn là gì?', tasks: createTaskSeed(me), projects: BASE_PROJECTS, me,
      nameOf: (id) => PEOPLE.find((p) => p.id === id)?.name ?? id, people: PEOPLE.map((p) => ({ id: p.id, name: p.name })),
    })
    expect(a?.text ?? '').not.toContain('Anh Minh')
  })
})
