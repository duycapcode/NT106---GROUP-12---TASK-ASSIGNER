import { normalizeText } from '@/shared/utils/text'

/* =============================================================
 * Soát câu trả lời của AI trước khi hiện ra (model 4B hay bịa):
 * - mã TF-… không có trong dữ liệu;
 * - hỏi về một người mà câu trả lời kể việc của người khác;
 * - một câu nói về đúng một việc mà ghi ngày khác hạn thật, hoặc gắn tên người không liên quan.
 * Không bắt được mọi lỗi (thiếu việc, nhận xét sai), chỉ những gì đối chiếu được với dữ liệu.
 * Backend có bản C# cùng quy tắc cho kênh nhóm: Services/AnswerCheck.cs.
 * ============================================================= */

export interface CheckTask {
  code: number
  /** Tên việc: AI hay nhắc việc bằng tên thay vì mã */
  title?: string
  /** Hạn dạng dd/mm */
  due: string
  /** Tên người làm và người duyệt (nếu có) */
  assignee: string | null
  reviewer?: string | null
}

export interface CheckInput {
  answer: string
  question: string
  tasks: CheckTask[]
  /** Tên mọi người có thể được nhắc tới (thành viên, người làm) */
  people: string[]
  /** Hôm nay dạng dd/mm (được phép xuất hiện trong câu) */
  today: string
}

const norm = (s: string) => normalizeText(s).replace(/\s+/g, ' ').trim()
const codesIn = (s: string) => [...new Set([...s.matchAll(/\bTF-?\s?(\d+)\b/gi)].map((m) => Number(m[1])))]
const datesIn = (s: string) =>
  [...s.matchAll(/\b(\d{1,2})\/(\d{1,2})(?:\/\d{2,4})?\b/g)].map((m) => `${m[1].padStart(2, '0')}/${m[2].padStart(2, '0')}`)

/** Đại từ hay gặp trong câu trả lời: không coi là tên người */
const PRONOUNS = new Set(['bạn', 'tôi', 'mình', 'anh', 'chị', 'em', 'ai', 'khách', 'nhóm'])

/**
 * Những người được nhắc trong đoạn chữ: tên đầy đủ (bỏ dấu cũng nhận), hoặc tên gọi nếu chỉ một người trùng.
 * Tên một chữ phải khớp cả dấu: bỏ dấu thì "mình" thành "minh", trùng tên gọi của "Anh Minh".
 */
export function peopleIn(text: string, people: string[]): string[] {
  const lower = text.toLowerCase().normalize('NFC')
  const plain = norm(text)
  const has = (hay: string, words: string) =>
    words.length >= 2 &&
    new RegExp(`(^|[^\\p{L}\\p{N}])${words.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}([^\\p{L}\\p{N}]|$)`, 'u').test(hay)
  // Tên một chữ trùng đại từ ("Bạn", "Tôi"...) không dùng để nhận người: AI dùng các chữ này liên tục
  const named = [...new Set(people.filter((p) => p.trim() && !PRONOUNS.has(p.trim().toLowerCase())))]
  const full = named.filter((p) =>
    norm(p).includes(' ') ? has(plain, norm(p)) : has(lower, p.toLowerCase().normalize('NFC').trim()),
  )
  if (full.length) return full
  const byGiven = named.filter((p) => p.trim().includes(' ') && has(lower, p.toLowerCase().normalize('NFC').trim().split(/\s+/).pop() ?? ''))
  return byGiven.length === 1 ? byGiven : []
}

/**
 * Đầu tên việc (bỏ dấu) để nhận ra khi AI nhắc việc bằng tên và viết tắt ("vẽ sơ đồ kiến trúc" cho
 * "Vẽ sơ đồ kiến trúc hệ thống"): 4 chữ đầu nếu tên từ 5 chữ, không thì 3 chữ ("lập kế hoạch" quá chung).
 */
const titleKey = (title: string) => {
  const words = norm(title).split(' ')
  return words.slice(0, words.length >= 5 ? 4 : 3).join(' ')
}

/** Danh sách lỗi đối chiếu được; rỗng = không thấy gì sai. */
export function checkAnswer(inp: CheckInput): string[] {
  const issues: string[] = []
  const byCode = new Map(inp.tasks.map((t) => [t.code, t]))
  const same = (a: string | null | undefined, b: string) => !!a && norm(a) === norm(b)
  // Việc được nhắc tới: theo mã TF-…, hoặc theo tên việc (chỉ khi tên đủ dài và không trùng việc khác)
  const keys = new Map<string, number[]>()
  for (const t of inp.tasks) {
    const k = t.title ? titleKey(t.title) : ''
    if (k.split(' ').length >= 3 || k.length >= 12) keys.set(k, [...(keys.get(k) ?? []), t.code])
  }
  const mentioned = (text: string) => {
    const plain = ` ${norm(text).replace(/[^\p{L}\p{N}]+/gu, ' ')} `
    const byTitle = [...keys].filter(([k, codes]) => codes.length === 1 && plain.includes(` ${k} `)).map(([, c]) => c[0])
    return [...new Set([...codesIn(text), ...byTitle])]
  }

  // 1. Mã việc không có trong dữ liệu
  for (const c of codesIn(inp.answer)) {
    if (!byCode.has(c) && !codesIn(inp.question).includes(c)) issues.push(`TF-${c} không có trong dữ liệu công việc`)
  }

  // 2. Hỏi về một người (không hỏi theo mã việc): mọi việc được kể phải do người đó làm hoặc duyệt
  const asked = codesIn(inp.question).length ? [] : peopleIn(inp.question, inp.people)
  if (asked.length === 1) {
    const who = asked[0]
    for (const c of mentioned(inp.answer)) {
      const t = byCode.get(c)
      if (t && !same(t.assignee, who) && !same(t.reviewer, who))
        issues.push(`TF-${c} không phải việc của ${who} (người làm: ${t.assignee ?? 'chưa giao'})`)
    }
  }

  // 3. Từng câu nói về đúng một việc: ngày phải là hạn thật (hoặc hôm nay), tên người phải liên quan tới việc đó
  for (const clause of inp.answer.split(/\n|(?<=[.;!?])\s+/)) {
    const codes = mentioned(clause)
    if (codes.length !== 1) continue
    const t = byCode.get(codes[0])
    if (!t) continue
    for (const d of datesIn(clause)) {
      if (d !== t.due && d !== inp.today) issues.push(`hạn của TF-${t.code} là ${t.due}, không phải ${d}`)
    }
    if (asked.length !== 1) {
      for (const p of peopleIn(clause, inp.people)) {
        if (!same(t.assignee, p) && !same(t.reviewer, p))
          issues.push(`${p} không làm TF-${t.code} (người làm: ${t.assignee ?? 'chưa giao'})`)
      }
    }
  }
  return [...new Set(issues)]
}

/** Lời nhắc gửi lại cho AI khi câu trả lời có lỗi. */
export const retryNote = (issues: string[]) =>
  `Câu trả lời vừa rồi có chỗ không khớp dữ liệu: ${issues.join('; ')}. ` +
  'Hãy trả lời lại câu hỏi trước, chỉ dùng đúng mã việc, tên người và ngày có trong dữ liệu công việc.'

/** Câu báo khi AI vẫn sai sau khi hỏi lại: không hiện câu bịa. */
export const unsureText = (issues: string[]) =>
  `Mình chưa trả lời chắc chắn được câu này (AI nhắc tới thông tin không khớp dữ liệu: ${issues.slice(0, 2).join('; ')}). ` +
  'Bạn thử hỏi cụ thể hơn, ví dụ "Hạn của TF-… là ngày nào?" hoặc "Huy đang làm những việc gì?", mình sẽ trả lời từ dữ liệu thật.'
