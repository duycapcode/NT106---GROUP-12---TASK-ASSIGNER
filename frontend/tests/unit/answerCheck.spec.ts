import { describe, expect, it } from 'vitest'
import { checkAnswer, peopleIn, wrongWeekdays, type CheckTask } from '@/features/workspace/assistant/answerCheck'
import { factAnswer } from '@/features/workspace/assistant/assistantFacts'
import { BASE_PROJECTS, createTaskSeed } from '@/features/workspace/tasks/seed'
import { PEOPLE } from '@/features/workspace/groups/data'

// Việc nhóm Đồ án NT106 đúng như dữ liệu đã gửi cho AI khi đo
const tasks: CheckTask[] = [
  { code: 159, title: 'Vẽ sơ đồ kiến trúc hệ thống', due: '18/12', assignee: 'Minh Khoa', status: 'Chờ duyệt' },
  { code: 157, title: 'Xây dựng server chat TCP', due: '19/12', assignee: 'Huy Nguyễn', status: 'Đang làm' },
  { code: 162, title: 'Kiểm thử kết nối socket', due: '21/12', assignee: 'Minh Khoa', status: 'Cần làm' },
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

  it('bắt câu khẳng định sai trạng thái, không bắt lời khuyên hay phủ định', () => {
    expect(check('TF-157 sao rồi?', 'TF-157 đã xong.')).toEqual(['TF-157 đang ở trạng thái Đang làm, không phải đã xong'])
    expect(check('TF-162 sao rồi?', 'TF-162 đang chờ duyệt.')).toEqual(['TF-162 đang ở trạng thái Cần làm, không phải chờ duyệt'])
    expect(check('TF-157 sao rồi?', 'TF-157 chưa bắt đầu.')).toEqual(['TF-157 đang ở trạng thái Đang làm, không phải chưa bắt đầu'])
    expect(check('TF-159 sao rồi?', 'TF-159 đang chờ duyệt.')).toEqual([])
    expect(check('Gợi ý?', 'Nên hoàn tất TF-157 rồi gửi chờ duyệt trước 19/12.')).toEqual([])
    expect(check('TF-157 xong chưa?', 'TF-157 chưa xong, Huy Nguyễn đang làm.')).toEqual([])
  })

  it('bắt cụm "TF-a và TF-b do P" khi có mã không phải của P (lỗi gặp khi chạy AI thật)', () => {
    expect(check('Gợi ý thứ tự làm việc?', 'Tiếp theo là TF-157 và TF-162 do Minh Khoa đang bận.')).toEqual([
      'Minh Khoa không làm TF-157 (người làm: Huy Nguyễn)',
    ])
    expect(check('Gợi ý?', 'TF-159 (vẽ sơ đồ), TF-162 của Minh Khoa cần xong trước.')).toEqual([])
    expect(check('Gợi ý?', 'Làm TF-157 và TF-162 rồi giao cho nhóm kiểm tra.')).toEqual([])
  })

  it('kế hoạch theo ngày: ngày đầu dòng là ngày làm, nhưng không được xếp sau hạn', () => {
    expect(check('Lên kế hoạch TF-157', '- thứ Sáu 18/12: làm phần kết nối của TF-157\n- Thứ Bảy (19/12): chạy thử TF-157')).toEqual([])
    expect(check('Lên kế hoạch TF-157', '- thứ Hai 21/12: làm TF-157')).toEqual(['TF-157 hạn 19/12, không xếp sang 21/12'])
    expect(check('Lên kế hoạch TF-157, nộp ngày 22/12', '- thứ Hai 21/12: làm TF-157')).toEqual([])
    expect(check('Lên kế hoạch TF-157', '- 18/12: làm TF-157, hạn 20/12')).toEqual(['hạn của TF-157 là 19/12, không phải 20/12'])
  })

  it('bắt thứ không khớp ngày khi chia lịch (lỗi gặp khi chạy AI thật)', () => {
    // hôm nay thứ Sáu 25/12/2026, còn 2 ngày tới Chủ nhật
    expect(wrongWeekdays('- thứ Sáu 25/12: a\n- Chủ nhật 27/12: b\n- thứ Sáu 01/01: c\n- thứ Bảy, 02/01/2027: d', '25/12', 2)).toEqual([])
    expect(wrongWeekdays('- thứ Sáu 01/02: xem lại câu sai', '25/12', 2)).toEqual(['ngày 01/02 là thứ hai, không phải thứ sáu'])
  })

  it('bắt câu sai mốc thời gian (lỗi gặp khi chạy AI thật)', () => {
    // hôm nay 17/12: TF-159 hạn 18/12 là ngày mai, TF-158 hạn 22/12
    expect(check('Gợi ý?', 'Ưu tiên xử lý TF-159 vì đã hết hạn ngày mai.')).toEqual(['TF-159 chưa trễ hạn (hạn 18/12)'])
    expect(check('Tóm tắt?', 'Đồng bộ dữ liệu thời gian thực đang được xử lý với hạn chót là ngày mai.')).toEqual([
      'TF-158 hạn là 22/12, không phải ngày mai',
    ])
    expect(check('Gợi ý?', 'TF-157 hạn hôm nay.')).toEqual(['TF-157 hạn là 19/12, không phải hôm nay'])
    expect(check('Gợi ý?', 'TF-159 hết hạn ngày mai, nên làm TF-159 ngay hôm nay.')).toEqual([])
    expect(check('Gợi ý?', 'TF-157 chưa trễ hạn, nên làm xong hôm nay.')).toEqual([])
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

describe('Soát tên việc ghi sau mã', () => {
  const t11: CheckTask = { code: 11, title: '123', due: '20/12', assignee: 'Vị vua không ngai giữa thời loạn thế', status: 'Đang làm' }
  const all = [...tasks, t11]
  const issuesOf = (answer: string) =>
    checkAnswer({ question: 'việc đó xong chưa?', answer, tasks: all, people, today: '17/12' }).filter((i) => i.includes('ghi sai tên việc'))

  it.each([
    'TF-11 là việc viết truyện ngắn với đề tài "Vị vua không ngai giữa thời loạn thế", đang được làm.',
    'TF-11 «Viết báo cáo»: đang làm.',
    'TF-157 (“Vẽ sơ đồ kiến trúc”) còn 2 ngày.',
  ])('bắt tên sai: %s', (answer) => expect(issuesOf(answer)).not.toHaveLength(0))

  it.each([
    'TF-11 «123»: Đang làm.',
    'TF-157 là việc server chat của Huy Nguyễn, hạn 19/12.',
    'TF-157 là việc gấp nhất, nên làm trước.',
    'TF-157 là việc của Huy Nguyễn.',
    'Ưu tiên TF-157 (hạn 19/12) trước.',
    'TF-157 «Xây dựng server chat TCP» đang làm.',
  ])('cho qua: %s', (answer) => expect(issuesOf(answer)).toHaveLength(0))
})
