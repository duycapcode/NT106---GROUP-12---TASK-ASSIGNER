import { normalizeText } from '@/shared/utils/text'

/* =============================================================
 * Soát câu trả lời của AI trước khi hiện ra (model 4B hay bịa):
 * - mã TF-… không có trong dữ liệu;
 * - hỏi về một người mà câu trả lời kể việc của người khác;
 * - một câu nói về đúng một việc mà ghi ngày khác hạn thật, hoặc gắn tên người không liên quan;
 * - ghi tên việc ngay sau mã ("TF-11 «…»", "TF-11 là việc …") mà không khớp tên thật.
 * Không bắt được mọi lỗi (thiếu việc, nhận xét sai), chỉ những gì đối chiếu được với dữ liệu.
 * Backend có bản C# cùng quy tắc cho kênh nhóm: Services/AnswerCheck.cs.
 * ============================================================= */

export interface CheckTask {
  code: number
  /** Tên việc: AI hay nhắc việc bằng tên thay vì mã */
  title?: string
  /** Hạn dạng dd/mm */
  due: string
  /** Trạng thái theo nhãn hiển thị: Cần làm / Đang làm / Chờ duyệt / Hoàn tất */
  status?: string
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
  /** Số ngày tới Chủ nhật tuần này, để bắt câu xếp việc hạn tuần này sang tuần sau */
  toSunday?: number
}

const norm = (s: string) => normalizeText(s).replace(/\s+/g, ' ').trim()
const codesIn = (s: string) => [...new Set([...s.matchAll(/\bTF-?\s?(\d+)\b/gi)].map((m) => Number(m[1])))]
const datesIn = (s: string) =>
  [...s.matchAll(/\b(\d{1,2})\/(\d{1,2})(?:\/\d{2,4})?\b/g)].map((m) => `${m[1].padStart(2, '0')}/${m[2].padStart(2, '0')}`)

/** Đầu dòng kế hoạch "- thứ Bảy 26/12: …": là ngày làm, không phải hạn của việc */
const PLAN_DAY =
  /^[\s\-•*]*(?:(?:hôm nay|ngày mai|ngày|thứ\s+\p{L}+|chủ nhật|t[2-7]|cn)[\s,(]*)*(\d{1,2}\/\d{1,2})(?:\/\d{2,4})?\)?\**\s*(?:\([^)\d]*\)\s*)?[:–-]/iu

/** Cụm mã việc (có thể kèm tên trong ngoặc) rồi "do/của/giao cho" + tên người */
const CODE_ITEM = String.raw`TF-?\s?\d+(?:\s*\([^)]*\))?`
const OWNED = new RegExp(String.raw`((?:${CODE_ITEM}\s*(?:,|và)\s*)+${CODE_ITEM})\s+(?:đều\s+)?(?:do|của|thuộc về|giao cho)\s+([^.,;:!?\n]+)`, 'giu')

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

/**
 * Câu khẳng định trạng thái trái với dữ liệu. Chỉ xét câu nói rõ (đã xong, chờ duyệt, chưa bắt đầu);
 * bỏ qua "đang làm" vì "Huy đang làm TF-157" thường chỉ có nghĩa là phụ trách.
 */
export function statusClaim(clause: string, status: string): string | null {
  const s = norm(status)
  // Bỏ phủ định và lời khuyên ("chưa xong", "gửi chờ duyệt", "chuyển sang chờ duyệt")
  const t = ` ${norm(clause).replace(/[^\p{L}\p{N}]+/gu, ' ')} `
    .replace(/ chua (xong|hoan tat|hoan thanh) /g, ' ')
    .replace(/ (gui|nop|chuyen sang|de|roi) cho duyet /g, ' ')
  if (/ (da xong|xong roi|da hoan tat|da hoan thanh|trang thai hoan tat) /.test(t) && s !== 'hoan tat') return 'đã xong'
  if (/ cho (duyet|ban duyet|toi duyet) /.test(t) && s !== 'cho duyet') return 'chờ duyệt'
  if (/ chua bat dau /.test(t) && s !== 'can lam') return 'chưa bắt đầu'
  return null
}

/** Số ngày từ hôm nay tới hạn, cả hai dạng dd/mm (qua năm mới vẫn đúng) */
function daysLeft(today: string, due: string): number {
  const day = (dm: string) => {
    const [d, m] = dm.split('/').map(Number)
    return Date.UTC(2001, m - 1, d) / 864e5
  }
  const n = day(due) - day(today)
  return n > 182 ? n - 365 : n < -182 ? n + 365 : n
}

/** Câu nói về thời hạn trái với dữ liệu: "đã hết hạn" khi chưa trễ, "hạn hôm nay/ngày mai" khi không phải. */
export function timeClaim(clause: string, due: string, today: string, toSunday?: number): string | null {
  const t = ` ${norm(clause).replace(/[^\p{L}\p{N}]+/gu, ' ')} `
  const left = daysLeft(today, due)
  const DUE_WORD = '(han|han chot|het han|den han|chot)( la| vao)?'
  if (/ (da het han|da qua han|da tre han|bi tre han|dang tre han|da bi tre) /.test(t) && left >= 0)
    return `chưa trễ hạn (hạn ${due})`
  if (new RegExp(` ${DUE_WORD} hom nay `).test(t) && left !== 0) return `hạn là ${due}, không phải hôm nay`
  if (new RegExp(` ${DUE_WORD} ngay mai `).test(t) && left !== 1) return `hạn là ${due}, không phải ngày mai`
  // "làm TF-30 vào tuần tới" khi hạn ngay tuần này; bỏ qua lời dặn "đừng để sang tuần sau"
  if (toSunday !== undefined && left >= 0 && left <= toSunday && / tuan (toi|sau) /.test(t) && !/ (dung|khong|tranh|truoc) /.test(t))
    return `có hạn ${due} ngay trong tuần này, không để sang tuần sau`
  return null
}

const WEEKDAYS = ['chủ nhật', 'thứ hai', 'thứ ba', 'thứ tư', 'thứ năm', 'thứ sáu', 'thứ bảy']

/** "thứ Sáu 01/02" khi 01/02 là thứ Hai: AI chép nhầm ngày lúc chia lịch. */
export function wrongWeekdays(answer: string, today: string, toSunday: number, year = new Date().getFullYear()): string[] {
  const weekday = (d: number, m: number, y: number) => {
    const date = new Date(Date.UTC(2000, m - 1, d))
    date.setUTCFullYear(y, m - 1, d)
    return WEEKDAYS[date.getUTCDay()]
  }
  const out: string[] = []
  for (const m of answer.normalize('NFC').matchAll(/(chủ nhật|thứ (?:hai|ba|tư|năm|sáu|bảy))[\s,(]+(?:ngày\s+)?(\d{1,2}\/\d{1,2})(?:\/(\d{4}))?(?!\d)/giu)) {
    const day = datesIn(m[2])[0]
    if (!day) continue
    const [d, mo] = day.split('/').map(Number)
    const near = daysLeft(today, day)
    const said = m[1].toLowerCase()
    // Ghi rõ năm thì tính theo năm đó; ngày xa không ghi năm ("trung thu là thứ Tư 15/09") có thể là năm trước hoặc năm sau
    if (!m[3] && Math.abs(near) > 60 && [year - 1, year, year + 1].some((y) => weekday(d, mo, y) === said)) continue
    const real = m[3] ? weekday(d, mo, Number(m[3])) : WEEKDAYS[(((7 - toSunday + near) % 7) + 7) % 7]
    if (real !== said) out.push(`ngày ${day} là ${real}, không phải ${m[1].toLowerCase()}`)
  }
  return out
}

/** Danh sách lỗi đối chiếu được; rỗng = không thấy gì sai. */
// "TF-157 là việc gấp nhất / của Huy / cần làm ngay": nói về việc, không phải tên việc
const DESCRIBES = new RegExp(
  '^(gap|quan trong|can|nen|dang|da|uu tien|co|duy nhat|cua|do|chua|sap|con|cuoi|dau|tiep|kho|de|lon|nho|moi|cu|tre|het|qua|it|nhieu|' +
    'lien quan|chinh|phu|nay|kia|ban|minh|toi|nhom|duoc|bi|phai|se|cung|rat|hon|nhat|hien|vua|kem|thu|ma|ve|trong|cho|duoi|tren)\\b',
)

/** Phần sau tên việc: "server chat của Huy Nguyễn", "báo cáo hạn 23/12" */
const TITLE_TAIL = /\s(?:của|do|thuộc|giao cho|hạn|đang|đã|còn|vì|nên|cần)\s/iu

/** Hai tên chỉ cùng một việc: chứa nhau, hoặc ít nhất nửa số từ (của tên ngắn hơn) trùng nhau. */
export function titleMatches(claim: string, title: string): boolean {
  const clean = (x: string) => norm(x).replace(/[^\p{L}\p{N}]+/gu, ' ').trim()
  const words = (x: string) => new Set(x.split(' ').filter((w) => w.length >= 2 || /^\d+$/.test(w)))
  const [c, t] = [clean(claim), clean(title)]
  if (!c || !t || c.includes(t) || t.includes(c)) return true
  const [cw, tw] = [words(c), words(t)]
  if (!cw.size || !tw.size) return true
  return [...cw].filter((w) => tw.has(w)).length / Math.min(cw.size, tw.size) >= 0.5
}

/** Câu trả lời ghi tên việc ngay sau mã TF-code ("TF-11 «…»", "TF-11 là việc …") mà không khớp tên thật. */
export function wrongTitle(answer: string, code: number, title: string): boolean {
  const quoted = new RegExp(String.raw`\bTF-?\s?${code}\b\s*\(?\s*[«"“]([^»"”\n]{1,80})[»"”]`, 'giu')
  const named = new RegExp(
    String.raw`\bTF-?\s?${code}\b\s*(?:là|:|–|-)\s*(?:(?:một|1)\s+)?(?:việc|công việc|nhiệm vụ|task)\s+([^,.;:!?\n(]+)`,
    'giu',
  )
  const claims = [
    ...[...answer.matchAll(quoted)].map((m) => m[1]),
    ...[...answer.matchAll(named)].map((m) => m[1].split(TITLE_TAIL)[0]).filter((c) => !DESCRIBES.test(norm(c))),
  ]
  return claims.some((c) => !titleMatches(c, title))
}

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

  if (inp.toSunday !== undefined) issues.push(...wrongWeekdays(inp.answer, inp.today, inp.toSunday))

  // 1. Mã việc không có trong dữ liệu
  for (const c of codesIn(inp.answer)) {
    if (!byCode.has(c) && !codesIn(inp.question).includes(c)) issues.push(`TF-${c} không có trong dữ liệu công việc`)
  }
  // Tên việc ghi sau mã phải đúng (không trích lại tên AI ghi: lỗi có thể hiện ra cho người dùng)
  for (const t of inp.tasks) {
    if (t.title && wrongTitle(inp.answer, t.code, t.title)) issues.push(`TF-${t.code} tên là «${t.title}», AI ghi sai tên việc`)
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
    const plan = PLAN_DAY.exec(clause)
    if (plan) {
      const day = datesIn(plan[1])[0]
      // Người dùng tự nêu ngày xa hơn ("thi ngày 02/01") thì được xếp tới ngày đó
      const askedLater = datesIn(inp.question).some((d) => daysLeft(day, d) >= 0)
      if (!askedLater && daysLeft(inp.today, t.due) >= 0 && daysLeft(t.due, day) > 0) issues.push(`TF-${t.code} hạn ${t.due}, không xếp sang ${day}`)
    }
    for (const d of datesIn(plan ? clause.slice(plan[0].length) : clause)) {
      if (d !== t.due && d !== inp.today) issues.push(`hạn của TF-${t.code} là ${t.due}, không phải ${d}`)
    }
    const claim = t.status ? statusClaim(clause, t.status) : null
    if (claim) issues.push(`TF-${t.code} đang ở trạng thái ${t.status}, không phải ${claim}`)
    const time = timeClaim(clause, t.due, inp.today, inp.toSunday)
    if (time) issues.push(`TF-${t.code} ${time}`)
    if (asked.length !== 1) {
      for (const p of peopleIn(clause, inp.people)) {
        if (!same(t.assignee, p) && !same(t.reviewer, p))
          issues.push(`${p} không làm TF-${t.code} (người làm: ${t.assignee ?? 'chưa giao'})`)
      }
    }
  }
  // 4. "TF-157 và TF-162 do Minh Khoa…" / "TF-159, TF-162 của Minh Khoa": mọi mã trong cụm phải là việc của người đó
  if (asked.length !== 1) {
    for (const m of inp.answer.matchAll(OWNED)) {
      const owner = m[2].toLowerCase()
      const who = peopleIn(m[2], inp.people).find((p) =>
        [p, p.trim().split(/\s+/).pop()!].some((w) => owner.startsWith(w.toLowerCase())),
      )
      if (!who) continue
      for (const c of codesIn(m[1])) {
        const t = byCode.get(c)
        if (t && !same(t.assignee, who) && !same(t.reviewer, who))
          issues.push(`${who} không làm TF-${c} (người làm: ${t.assignee ?? 'chưa giao'})`)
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
export const unsureText = () =>
  'Mình chưa trả lời chắc chắn được câu này vì có chỗ không khớp dữ liệu công việc. ' +
  'Bạn thử hỏi cụ thể hơn, ví dụ "Việc nào sắp đến hạn?" hoặc "Huy đang làm những việc gì?", mình sẽ trả lời từ dữ liệu thật.'
