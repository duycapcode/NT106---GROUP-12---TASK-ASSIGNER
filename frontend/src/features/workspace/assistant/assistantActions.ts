import type { Project, Task, TaskPriority, TaskStatus } from '../types'
import { taskLabel } from '../tasks/taskNames'
import { todayISO } from '../utils/format'

/* =============================================================
 * Trợ lý làm việc thay người dùng: tạo, sửa, xoá công việc theo câu lệnh ("tạo việc viết báo cáo hạn thứ 6",
 * "giao TF-9 cho Huy", "xoá TF-12").
 *
 * Code đọc câu lệnh (mã việc, ngày, người, nhóm) vì model 4B hay nhầm ngày và bịa người; AI chỉ được nhờ
 * tách tên việc khi câu lệnh viết tự do quá (xem useAssistant). Lệnh KHÔNG chạy ngay: trợ lý hiện thẻ xác nhận
 * (sửa được), người dùng bấm Xác nhận mới gọi API; máy chủ vẫn kiểm tra quyền như khi làm tay.
 * ============================================================= */

export interface TaskChanges {
  title?: string
  due?: string
  /** Ngày bắt đầu ("từ hôm nay tới Chủ nhật"): công việc chỉ lưu hạn, nên khoảng này ghi vào mô tả */
  start?: string
  priority?: TaskPriority
  assigneeId?: string | null
  status?: TaskStatus
}

export type TaskCommand =
  | { kind: 'create'; title: string; projectId: string | null; due: string; priority: TaskPriority; assigneeId: string | null; start?: string }
  | { kind: 'update'; taskId: string; changes: TaskChanges }
  | { kind: 'delete'; taskIds: string[] }

/** aliases: biệt danh trong từng nhóm (tên hồ sơ "testAI", trong nhóm là "NhanAI") */
export interface Person { id: string; name: string; aliases?: string[] }

export interface CommandContext {
  tasks: Task[]
  projects: Project[]
  me: string
  /** Người có thể nhận việc (thành viên các nhóm), để nhận ra tên trong câu lệnh */
  people: Person[]
  today?: string
}

export type CreateCommand = Extract<TaskCommand, { kind: 'create' }>

/**
 * null: không phải câu lệnh (để trợ lý trả lời như thường).
 * ok: true: lệnh đã đọc được, chờ người dùng xác nhận.
 * ok: false: đúng là câu lệnh nhưng còn thiếu ý; needsTitle = thiếu tên việc (nhờ AI tách thử), draft = phần đã đọc được.
 */
export type ParseResult =
  | { ok: true; command: TaskCommand; note?: string }
  | { ok: false; reply: string; needsTitle?: boolean; draft?: CreateCommand }
  | null

/* ---------------- Bỏ dấu nhưng giữ nguyên vị trí từng ký tự ---------------- */

/** Bỏ dấu, chữ thường, giữ đúng độ dài để cắt câu gốc theo vị trí tìm được trên bản bỏ dấu. */
export function fold(s: string): string {
  let out = ''
  for (const ch of s) {
    const b = ch.normalize('NFD').replace(/\p{M}/gu, '').replace(/[đĐ]/g, 'd').toLowerCase()
    out += b.length === ch.length ? b : (b + ' '.repeat(ch.length)).slice(0, ch.length)
  }
  return out
}

/* ---------------- Ngày ---------------- */

const DAY_MS = 86_400_000
const iso = (d: Date) => d.toISOString().slice(0, 10)
const fromIso = (s: string) => new Date(`${s}T00:00:00Z`)
const addDays = (s: string, n: number) => iso(new Date(fromIso(s).getTime() + n * DAY_MS))

const WEEKDAYS: Record<string, number> = {
  '2': 1, hai: 1, '3': 2, ba: 2, '4': 3, tu: 3, '5': 4, nam: 4, '6': 5, sau: 5, '7': 6, bay: 6,
}

export interface Found<T> {
  value: T
  /** Vị trí bắt đầu cụm chữ (kể cả từ dẫn như "hạn", "cho") trong câu, để cắt tên việc */
  at: number
  /** Vị trí ngay sau cụm chữ (chỉ có ở hạn chót) */
  end?: number
}

/** Hạn chót trong câu (đã bỏ dấu): "hạn thứ 6", "mai", "20/12", "3 ngày nữa", "cuối tuần", "tuần sau". */
export function findDue(f: string, today: string): Found<string> | null {
  const lead = String.raw`(?:(?:tu nay\s+)?(?:(?:han chot|han|deadline)(?:\s+(?:sang|thanh|den|toi))?|truoc|vao|(?:den|toi)(?:\s+het)?|het|lam xong|xong)\s+)?(?:la\s+)?(?:ngay\s+)?`
  const hits: Found<string>[] = []
  const add = (re: RegExp, value: (m: RegExpExecArray) => string | null) => {
    const m = re.exec(f)
    const v = m && value(m)
    if (m && v) hits.push({ value: v, at: m.index + (m[0].length - m[0].trimStart().length), end: m.index + m[0].length })
  }
  const year = Number(today.slice(0, 4))
  add(new RegExp(String.raw`(^|\s)${lead}(\d{1,2})[/.-](\d{1,2})(?:[/.-](\d{2,4}))?(?![\d/])`), (m) => {
    const d = Number(m[2]), mo = Number(m[3])
    let y = m[4] ? Number(m[4].length === 2 ? `20${m[4]}` : m[4]) : year
    if (d < 1 || d > 31 || mo < 1 || mo > 12) return null
    let s = `${y}-${String(mo).padStart(2, '0')}-${String(d).padStart(2, '0')}`
    // Không ghi năm mà ngày đã qua: hiểu là năm sau
    if (!m[4] && s < today) s = `${++y}-${s.slice(5)}`
    return iso(fromIso(s)) === s ? s : null
  })
  add(new RegExp(String.raw`(^|\s)${lead}(hom nay|toi nay|chieu nay|sang nay|trong ngay)\b`), () => today)
  add(new RegExp(String.raw`(^|\s)(?:(?:han|truoc|vao|den|toi)\s+)?ngay mai\b|(^|\s)(?:han|truoc|vao|den|toi)\s+mai\b`), () => addDays(today, 1))
  add(new RegExp(String.raw`(^|\s)${lead}(ngay kia|ngay mot)\b`), () => addDays(today, 2))
  add(new RegExp(String.raw`(^|\s)${lead}(\d{1,3})\s*ngay\s*(nua|toi)\b`), (m) => addDays(today, Number(m[2])))
  add(new RegExp(String.raw`(^|\s)${lead}(\d{1,2})\s*tuan\s*(nua|toi)\b`), (m) => addDays(today, 7 * Number(m[2])))
  add(new RegExp(String.raw`(^|\s)${lead}(dau|giua|cuoi) thang(?!\s*\d)( sau| toi| nay)?\b`), (m) => {
    const next = m[3] && m[3] !== ' nay' ? 1 : 0
    const at = (month: number, day: number) => iso(new Date(Date.UTC(year, Number(today.slice(5, 7)) - 1 + month, day)))
    return m[2] === 'dau' ? at(next, 1) : m[2] === 'giua' ? at(next, 15) : at(next + 1, 0)
  })
  add(new RegExp(String.raw`(^|\s)${lead}dau tuan (sau|toi)\b`), () => addDays(today, 8 - (fromIso(today).getUTCDay() || 7)))
  add(new RegExp(String.raw`(^|\s)${lead}(thu\s*(2|3|4|5|6|7|hai|ba|tu|nam|sau|bay)|t([2-7])|chu nhat|cn)\b(?:\s+(?:(tuan sau|tuan toi)|tuan nay))?`), (m) => {
    const day = m[3] ?? m[4]
    // Thứ 2 = 1 … Chủ nhật = 7
    const want = day ? WEEKDAYS[day] : 7
    const now = fromIso(today).getUTCDay() || 7
    // "thứ 2 tuần sau" là thứ 2 của tuần lịch kế tiếp, không phải thứ 2 gần nhất cộng 7 ngày
    return addDays(today, m[5] ? 7 - now + want : (want - now + 7) % 7)
  })
  add(new RegExp(String.raw`(^|\s)${lead}cuoi tuan( sau| toi)?\b`), (m) => {
    const now = fromIso(today).getUTCDay()
    return addDays(today, ((7 - now) % 7) + (m[2] ? 7 : 0))
  })
  if (!hits.length) add(new RegExp(String.raw`(^|\s)${lead}(tuan sau|tuan toi)\b`), () => addDays(today, 7))
  const first = [...hits].sort((a, b) => a.at - b.at)[0]
  if (!first) return null
  // "Chủ nhật 27/12": ngày ghi rõ đứng liền sau thứ thì lấy ngày ghi rõ
  const exact = hits.find((h) => h !== first && /^\d/.test(f.slice(h.at).replace(/^ngay\s+/, '')) && h.at - (first.end ?? 0) <= 3)
  return exact ? { value: exact.value, at: first.at, end: exact.end } : first
}

const START_RE = /(^|\s)(?:(?:trong\s+)?(?:khoang\s+)?thoi gian\s+(?:dien ra\s+)?(?:la\s+)?)?(?:tu|bat dau tu)\s+(?:(bay gio|bay h|gio|gioi|hom nay|nay)|(ngay \d{1,2}[/-]\d{1,2}|\d{1,2}[/-]\d{1,2}|ngay mai|mai|ngay kia|thu\s*(?:[2-7]|hai|ba|tu|nam|sau|bay)|t[2-7]|chu nhat|cn))(?=\s+(?:cho\s+)?(?:toi|den)\b)/

/** Khoảng thời gian "từ bây giờ tới chủ nhật": ngày bắt đầu và hạn. null nếu câu không có "từ … tới …". */
export function findRange(f: string, today: string): { start: Found<string>; due: Found<string> } | null {
  const m = START_RE.exec(f)
  if (!m) return null
  const at = m.index + m[1].length
  const end = m.index + m[0].length
  const start = m[2] ? today : findDue(`han ${m[3]}`, today)?.value
  // Hạn đọc từ phần sau, giữ nguyên vị trí chữ
  const due = findDue(' '.repeat(end) + f.slice(end), today)
  if (!start || !due) return null
  // "từ thứ 2 tới thứ 6" nói giữa tuần: thứ 6 là của tuần có thứ 2 đó
  const value = due.value < start ? addDays(due.value, 7) : due.value
  return value < start ? null : { start: { value: start, at, end }, due: { ...due, value } }
}

/* ---------------- Người, nhóm, ưu tiên ---------------- */

const esc = (s: string) => s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')

const ME = /^(toi|minh|em|tao|tui|t|mk|mik|ban than toi)\b/

/** "giao cho Huy", "cho mình", "người làm là An": id người nhận (null = bỏ giao) và vị trí cụm chữ. */
export function findAssignee(f: string, ctx: CommandContext): Found<string | null> | null {
  if (/\b(bo giao|huy giao|chua giao ai|khong giao ai)\b/.test(f)) {
    const at = f.search(/\b(bo giao|huy giao|chua giao ai|khong giao ai)\b/)
    return { value: null, at }
  }
  const re = /(^|\s)(giao lai cho|giao cho|chuyen cho|chuyen sang cho|cho|nguoi lam la|nguoi lam|phu trach la|phu trach|de)\s+/g
  let m: RegExpExecArray | null
  while ((m = re.exec(f))) {
    const at = m.index + m[1].length
    const after = m.index + m[0].length
    if (ME.test(f.slice(after))) return { value: ctx.me, at }
    // Tên phải đứng ngay sau "cho": khớp cả họ tên, hoặc một chữ trong tên ("Huy" của "Huy Nguyễn") nếu chỉ một người có chữ đó
    const seg = f.slice(after, after + 80)
    const starts = (n: string) => !!n && new RegExp('^' + esc(n) + '(?![\\p{L}\\p{N}])', 'u').test(seg)
    const names = (p: Person) => [p.name, ...(p.aliases ?? [])].map((n) => fold(n).trim()).filter(Boolean)
    const full = ctx.people.filter((p) => names(p).some(starts))
    let given = full.length ? full : ctx.people.filter((p) => names(p).some((n) => {
      const words = n.split(/\s+/)
      return words.length > 1 && words.some((w) => w.length >= 2 && starts(w))
    }))
    // Gõ thiếu chữ cuối ("giao cho testA"): nhận khi chỉ một người có tên bắt đầu như vậy
    if (!given.length && m[2] !== 'cho' && m[2] !== 'de') {
      const typed = /^[\p{L}\p{N}]{3,}/u.exec(seg)?.[0]
      if (typed) given = ctx.people.filter((p) => names(p).some((n) => n.startsWith(typed)))
    }
    if (given.length === 1) return { value: given[0].id, at }
  }
  return null
}

/** "giao cho Bình" mà không có ai tên Bình: chữ người dùng gõ, để báo lại thay vì lặng lẽ giao cho chính họ. */
export function findUnknownPerson(text: string, f: string): Found<string> | null {
  const m = /(^|\s)(giao lai cho|giao cho|nguoi lam la|phu trach la)\s+([^\s,.;!?"]+)/.exec(f)
  if (!m) return null
  const end = m.index + m[0].length
  return { value: text.slice(end - m[3].length, end), at: m.index + m[1].length }
}

/** Nhóm được nhắc tên trong câu ("trong nhóm test public", "cho đồ án mạng"). */
export function findProject(f: string, projects: Project[]): Found<string> | null {
  const named = projects
    .map((p) => ({ p, i: fold(p.name).trim() ? f.indexOf(fold(p.name).trim()) : -1 }))
    .filter((x) => x.i >= 0)
    .sort((a, b) => b.p.name.length - a.p.name.length)
  if (!named.length) return null
  const { p, i } = named[0]
  const before = f.slice(0, i)
  const lead = /(\s(trong|o|thuoc|vao|cho|cua)?\s*(nhom|du an|project)?\s*)$/.exec(before)
  return { value: p.id, at: lead ? i - lead[1].length + 1 : i }
}

const PRIORITY_RE = /(^|\s)(uu tien|muc uu tien|do uu tien|muc do)\s*(la\s+)?(cao|gap|quan trong|thap|trung binh|vua|binh thuong)\b|(^|\s)(rat gap|gap|khan cap)\b/

export function findPriority(f: string): Found<TaskPriority> | null {
  const m = PRIORITY_RE.exec(f)
  if (!m) return null
  const word = m[4] ?? m[6]
  const value: TaskPriority = /cao|gap|quan trong|khan cap/.test(word) ? 'high' : /thap/.test(word) ? 'low' : 'medium'
  return { value, at: m.index + (m[1] ?? m[5] ?? '').length }
}

/* ---------------- Câu lệnh ---------------- */

const CODE_RE = /\btf\s*-?\s*(\d+)\b/g
const CREATE_RE = /(^|\s)(?:(?:tao|them|lap|giao|ghi|len)\s+(?:giup\s+(?:minh|toi|em)\s+)?(?:mot\s+|1\s+|them\s+)?(?:cong viec|viec|task|nhiem vu|dau viec)(?!\s+con\b)|(?:tao|them|ghi)\s+(?:giup\s+(?:minh|toi|em)\s+)?lich(?!\s+(?:su|trinh)\b))(?:\s+moi)?\b/
const DELETE_RE = /(^|\s)(xoa|xoa bo|go bo|huy bo|xoa di)\b/
const UPDATE_RE = /(^|\s)(doi|sua|chuyen|danh dau|giao|gia han|lui han|day han|doi han|cap nhat|dat|chinh|set|bo giao|huy giao)\b/
/** Chỉ một việc mà không nói rõ việc nào. "việc đó / nó" có thể là việc ở câu trước nên để AI đọc. */
const VAGUE_TASK_RE = /\b(viec|task)\s+(kia|nao do|gi do)\b/
/** Hỏi cách làm ("tạo việc thế nào?") hay hỏi thông tin chứ không ra lệnh */
const HOW_RE = /\b(the nao|lam sao|lam the nao|cach nao|cach|huong dan|co the .* khong|duoc khong|o dau)\b/

/** Câu kết thúc bằng "?" là câu hỏi, trừ lời nhờ ("… giúp mình nhé?", "… được không?" đã loại ở HOW_RE). */
const isQuestion = (f: string) => /\?\s*$/.test(f) && !/\b(giup|nhe|nha|di|voi)\s*\?\s*$/.test(f)

function codesIn(f: string, ctx: CommandContext): { tasks: Task[]; missing: number[]; at: number } {
  const tasks: Task[] = []
  const missing: number[] = []
  let at = -1
  for (const m of f.matchAll(CODE_RE)) {
    if (at < 0) at = m.index ?? -1
    const t = ctx.tasks.find((x) => x.key === Number(m[1]))
    if (t) {
      if (!tasks.includes(t)) tasks.push(t)
    } else missing.push(Number(m[1]))
  }
  return { tasks, missing, at }
}

/** Các việc được nhắc bằng tên. Tên một chữ ("123") phải đứng sau chữ "việc" hoặc trong ngoặc kép. */
function tasksByTitle(f: string, ctx: CommandContext): Task[] {
  const hits = ctx.tasks.map((t) => ({ t, name: fold(t.title).trim() })).filter(({ name }) => {
    if (!name) return false
    const lead = name.split(/\s+/).length >= 2 ? String.raw`(^|[^\p{L}\p{N}])` : String.raw`(\b(viec|task)\s+["“«]?|["“«])`
    return new RegExp(lead + esc(name) + String.raw`(?![\p{L}\p{N}])`, 'u').test(f)
  })
  // "Sửa lỗi chat" cũng chứa "Sửa lỗi": lấy tên dài hơn
  return hits.filter((h) => !hits.some((o) => o.name !== h.name && o.name.includes(h.name))).map((h) => h.t)
}

function taskByTitle(f: string, ctx: CommandContext): Task | null {
  const hits = tasksByTitle(f, ctx)
  return hits.length === 1 ? hits[0] : null
}

/** Nhiều việc trùng tên: không đoán, nhất là khi xoá. */
const sameName = (list: Task[]): ParseResult => ({
  ok: false,
  reply: `Có ${list.length} việc tên ${taskLabel(list[0])} (hạn ${list.slice(0, 4).map((t) => (t.due ? dueText(t.due).slice(0, 5) : 'chưa đặt')).join(', ')}). Bạn mở đúng việc đó trong mục Công việc để làm giúp mình, cho khỏi nhầm.`,
})

/**
 * Che tên việc có sẵn (giữ nguyên độ dài) trước khi tìm động từ: việc tên "gỡ bỏ tính năng thừa" mà người dùng
 * nhờ giao lại thì chữ "gỡ bỏ" không phải lệnh xoá.
 */
function maskTitles(f: string, ctx: CommandContext): string {
  let out = f
  for (const t of ctx.tasks) {
    const name = fold(t.title).trim()
    if (name.split(/\s+/).length >= 2) out = out.split(name).join('_'.repeat(name.length))
  }
  return out
}

const clean = (s: string) =>
  s.replace(/^[\s:,\-–"“«']+/, '').replace(/[\s,.;:!?\-–"”»']+$/, '').replace(/\s+/g, ' ').trim()

/** Bỏ dấu ngoặc kép thừa quanh câu (chép lại câu mẫu của trợ lý): "tạo việc A, hạn mai → tạo việc A, hạn mai */
export function unwrap(text: string): string {
  const s = text.trim()
  const marks = s.match(/["“”«»]/g)?.length ?? 0
  if (marks === 1) return s.replace(/["“”«»]/, '').trim()
  return marks === 2 && /^["“«].*["”»]$/s.test(s) ? s.slice(1, -1).trim() : s
}

/** "tuần này có lịch ôn thi": bỏ phần dẫn để tên việc còn "Ôn thi". */
const INTRO_RE = /^\s*(?:(?:tuan nay|tuan sau|hom nay|ngay mai|toi nay|sap toi)\s+(?:(?:toi|minh|em)\s+)?(?:co lich|co buoi|co|can phai|phai|can)|(?:toi|minh|em)\s+(?:co lich|co buoi|co|can phai|phai|can)|co lich|co buoi)\s+/

/** Tên việc trong ngoặc kép ("…", “…”, «…») nếu có. */
function quoted(text: string): string | null {
  const m = /["“«]([^"”»]{2,200})["”»]/.exec(text)
  return m ? clean(m[1]) : null
}

function parseCreate(text: string, f: string, ctx: CommandContext, today: string): ParseResult {
  const m = CREATE_RE.exec(f)!
  const start = m.index + m[0].length
  // Đọc hạn sau phần dẫn: "ngày mai có lịch ôn thi tới hết t7" thì hạn là t7
  const intro = INTRO_RE.exec(f.slice(start))
  const from = start + (intro?.[0].length ?? 0)
  const later = intro ? findDue(' '.repeat(from) + f.slice(from), today) : null
  const range = findRange(f, today)
  const due = range?.due ?? later ?? findDue(f, today)
  const who = findAssignee(f, ctx)
  const unknown = who ? null : findUnknownPerson(text, f)
  const project = findProject(f, ctx.projects)
  const pr = findPriority(f)

  let title = quoted(text)
  if (!title) {
    // Tên việc là phần sau "tạo việc", cắt ở cụm đầu tiên nói về hạn/người/nhóm/ưu tiên
    const cuts = [range?.start.at, due?.at, who?.at, unknown?.at, project?.at, pr?.at].filter((x): x is number => x !== undefined && x >= from)
    const end = Math.min(text.length, ...cuts)
    const raw = text.slice(from, end)
    title = clean(raw.replace(/^\s*(:|-|–)?\s*/, '').replace(/^(là|tên là|tên|về|để)\s+/iu, ''))
      .replace(/\s+(giúp (tôi|mình|em)|nhé|nha)$/iu, '')
    // Đã có hạn rõ thì chữ "tuần này" ở cuối tên việc là thừa
    if (due) title = clean(title.replace(/\s+(trong\s+)?tuần này$/iu, ''))
    if (intro && title) title = title[0].toUpperCase() + title.slice(1)
  }
  const projectId = project?.value ?? (ctx.projects.length === 1 ? ctx.projects[0].id : null)
  const command: CreateCommand = {
    kind: 'create',
    title: title.slice(0, 200),
    projectId,
    due: due?.value ?? '',
    priority: pr?.value ?? 'medium',
    assigneeId: who ? who.value : unknown ? null : ctx.me,
    ...(range && { start: range.start.value }),
  }
  if (!title || title.length < 2) {
    return {
      ok: false,
      needsTitle: true,
      draft: command,
      reply: 'Bạn muốn tạo việc tên là gì? Ví dụ: "tạo việc Viết báo cáo tuần hạn thứ 6 giao cho mình".',
    }
  }
  return unknown ? { ok: true, command, note: unknownNote(unknown.value) } : { ok: true, command }
}

export const unknownNote = (name: string) => `Mình không thấy ai tên "${name}" trong các nhóm của bạn. Bạn chọn người làm trên thẻ giúp mình nhé.`

const STATUS_WORDS: [RegExp, TaskStatus][] = [
  [/\b(xong|hoan thanh|hoan tat|done)\b/, 'done'],
  [/\b(cho duyet|gui duyet|review)\b/, 'review'],
  [/\b(dang lam|bat dau lam|bat dau|doing)\b/, 'doing'],
  [/\b(can lam|chua lam|mo lai|todo)\b/, 'todo'],
]

function parseUpdate(text: string, f: string, task: Task, ctx: CommandContext, today: string): ParseResult {
  const changes: TaskChanges = {}
  const rename = /\b(doi ten|sua ten|dat ten|doi tieu de|sua tieu de)\b.*?\b(thanh|la|sang)\s+/.exec(f)
  if (rename) changes.title = (quoted(text.slice(rename.index)) ?? clean(text.slice(rename.index + rename[0].length))).slice(0, 200)

  const base = task.due && /^\d{4}-\d{2}-\d{2}$/.test(task.due) ? task.due : today
  const shift = (n: string, unit: string) => addDays(base, Number(n) * (unit === 'tuan' ? 7 : 1))
  // "gia hạn TF-9 3 ngày", "lùi hạn Viết báo cáo thêm 1 tuần", "dời TF-9 sớm hơn 2 ngày": tính từ hạn đang có
  const extend = rename ? null : (/\b(?:gia han|lui han|day han|lui|hoan)\s+(?:tf\s*-?\s*\d+\s+|_+\s+)?(\d{1,3})\s*(ngay|tuan)\b(?!\s*(?:nua|toi))/.exec(f)
    ?? /\bthem\s+(\d{1,3})\s*(ngay|tuan)\b/.exec(f))
  const earlier = rename ? null : /\bsom (?:hon |len )?(\d{1,3})\s*(ngay|tuan)\b/.exec(f)
  if (earlier) changes.due = shift(`-${earlier[1]}`, earlier[2])
  else if (extend) changes.due = shift(extend[1], extend[2])
  else if (!rename) {
    const due = findDue(f, today)
    if (due) changes.due = due.value
  }
  if (!rename) {
    const who = findAssignee(f, ctx)
    if (who) changes.assigneeId = who.value
    const pr = findPriority(f)
    if (pr) changes.priority = pr.value
    if (/\b(danh dau|chuyen|doi trang thai|cap nhat|dat|sang|thanh|la)\b/.test(f)) {
      const status = STATUS_WORDS.find(([re]) => re.test(f))
      if (status) changes.status = status[1]
    }
  }
  if (!Object.keys(changes).length) {
    return {
      ok: false,
      reply: `Bạn muốn đổi gì của ${taskLabel(task)}: tên, hạn, người làm, ưu tiên hay trạng thái? Ví dụ: đổi hạn ${taskLabel(task)} sang thứ 6.`,
    }
  }
  return { ok: true, command: { kind: 'update', taskId: task.id, changes } }
}

/** Đọc câu lệnh tạo / sửa / xoá việc. Xem ParseResult. */
export function parseCommand(question: string, ctx: CommandContext): ParseResult {
  const text = unwrap(question)
  const f = fold(text)
  const today = ctx.today ?? todayISO()
  if (!text || HOW_RE.test(f) || isQuestion(f)) return null

  const { tasks: coded, missing, at: codeAt } = codesIn(f, ctx)

  // Lệnh xoá phải là động từ đầu tiên: "đổi tên TF-9 thành xoá file rác", "tạo việc gỡ bỏ…" không phải xoá
  const verbs = maskTitles(f, ctx)
  const del = DELETE_RE.exec(verbs)
  const first = Math.min(CREATE_RE.exec(verbs)?.index ?? Infinity, UPDATE_RE.exec(verbs)?.index ?? Infinity)
  if (del && del.index < first) {
    // "xoá" phải là lệnh về việc: có mã việc, có chữ "việc/task" hoặc tên một việc
    const byName = coded.length ? null : taskByTitle(f, ctx)
    if (missing.length && !coded.length) return { ok: false, reply: `Không có công việc nào mã ${missing.map((n) => `TF-${n}`).join(', ')}.` }
    if (coded.length || byName) return { ok: true, command: { kind: 'delete', taskIds: (coded.length ? coded : [byName!]).map((t) => t.id) } }
    const twins = tasksByTitle(f, ctx)
    if (twins.length > 1) return new Set(twins.map((t) => fold(t.title).trim())).size === 1 ? sameName(twins) : { ok: true, command: { kind: 'delete', taskIds: twins.map((t) => t.id) } }
    if (/\b(cong viec|viec|task)\b/.test(f.slice(del.index)))
      return { ok: false, reply: 'Bạn muốn xoá việc nào? Ghi đúng tên việc giúp mình, ví dụ: xoá việc "Viết báo cáo".' }
    return null
  }

  if (CREATE_RE.test(f) && !(codeAt >= 0 && CREATE_RE.exec(f)!.index > codeAt)) {
    // "giao việc TF-9 cho Huy" là sửa việc có sẵn, không phải tạo mới
    if (!(coded.length && /(^|\s)giao\s/.test(f) && !/(^|\s)(tao|them|lap)\s/.test(f))) return parseCreate(text, f, ctx, today)
  }

  // "dời hạn cái việc kia đi": không mã, không tên việc thì hỏi lại ngay, khỏi chờ AI
  if (!coded.length && !missing.length && VAGUE_TASK_RE.test(verbs) && ACTION_RE.test(verbs) && !taskByTitle(f, ctx))
    return { ok: false, reply: 'Bạn nói việc nào? Ghi tên việc giúp mình, ví dụ: dời hạn việc "Viết báo cáo" sang thứ 6.' }

  if (UPDATE_RE.test(f) && (coded.length || missing.length)) {
    if (missing.length && !coded.length) return { ok: false, reply: `Không có công việc nào mã ${missing.map((n) => `TF-${n}`).join(', ')}.` }
    if (coded.length > 1) return { ok: false, reply: 'Mỗi lần mình sửa một việc thôi, bạn ghi tên một việc giúp mình nhé.' }
    return parseUpdate(text, verbs, coded[0], ctx, today)
  }
  // Nhắc việc bằng tên: "đổi hạn Viết báo cáo sang thứ 6"
  if (UPDATE_RE.test(verbs)) {
    const named = tasksByTitle(f, ctx)
    if (named.length === 1) {
      const r = parseUpdate(text, verbs, named[0], ctx, today)
      if (r?.ok) return r
    } else if (named.length > 1 && new Set(named.map((t) => fold(t.title).trim())).size === 1) return sameName(named)
  }
  return null
}

/* ---------------- Mô tả lệnh để hiện trên thẻ xác nhận ---------------- */

export const STATUS_TEXT: Record<TaskStatus, string> = { todo: 'Cần làm', doing: 'Đang làm', review: 'Chờ duyệt', done: 'Hoàn tất' }
export const PRIORITY_TEXT: Record<TaskPriority, string> = { high: 'Cao', medium: 'Trung bình', low: 'Thấp' }

export const dueText = (due: string) => (due ? `${due.slice(8, 10)}/${due.slice(5, 7)}/${due.slice(0, 4)}` : 'không có')

/* ---------------- AI Function Calling (máy chủ) ---------------- */

/**
 * Câu có vẻ là nhờ làm gì đó với công việc nhưng code chưa đọc được (viết tự do: "dời cái báo cáo sang thứ 6",
 * "phân công việc thiết kế cho An"): gửi cho AI chọn công cụ (xem backend AiTaskTools). Câu hỏi thì không.
 */
const ACTION_RE =
  /(^|\s)(tao|them|lap|giao|phan cong|xoa|go bo|huy bo|sua|doi|chuyen|dat|danh dau|gia han|lui|dai|day|hoan|cap nhat|ghi lai|len lich|bo giao|huy giao|giao lai|dua|nhan|keo)\b/
const TASK_WORD_RE = /\b(viec|cong viec|task|tf\s*-?\s*\d+|nhiem vu|deadline|han|bao cao|slide|ke hoach)\b/

export function looksLikeCommand(question: string): boolean {
  const f = fold(unwrap(question))
  if (!f || HOW_RE.test(f) || isQuestion(f)) return false
  return ACTION_RE.test(f) && (TASK_WORD_RE.test(f) || /(^|\s)(giao|phan cong|xoa|gia han|danh dau)\b/.test(f))
}

/** Các lệnh sau lệnh đầu, khi một câu nhờ nhiều việc */
export interface ServerCommandItem {
  command: TaskCommand | null
  reply: string | null
  note: string | null
}

export interface ServerCommandResult {
  more?: ServerCommandItem[]
  command: TaskCommand | null
  reply: string | null
  tool: string | null
  notCommand: boolean
  note: string | null
}

const JOIN = String.raw`(?:(?:^|\s)(?:va|roi|xong|sau do|dong thoi|cung voi)\s+|[,;\n]\s*(?:va\s+|roi\s+)?)`
const NEXT_CREATE_RE = new RegExp(String.raw`${JOIN}(?:(?:tao|them|lap)\s+)?(?:them\s+|mot\s+|1\s+)?(?:cong viec|viec|task)\s+(?!nay\b|do\b|kia\b|nay\b|o\b|trong\b|thuoc\b)`)
const NEXT_ACTION_RE = new RegExp(String.raw`${JOIN}(?:tao|them|xoa|giao|phan cong|danh dau|doi|chuyen|gia han|lui|dat|sua)\s`)

/**
 * Một câu nhờ nhiều việc ("tạo việc A và việc B", "đánh dấu xong TF-9 rồi giao TF-12 cho An"): code chỉ đọc được
 * một lệnh nên phải nhờ AI tách, không thì phần sau bị bỏ hoặc dính vào tên việc.
 */
export function hasSeveral(question: string, ctx: CommandContext): boolean {
  const text = unwrap(question)
  const f = fold(text)
  if (HOW_RE.test(f) || isQuestion(f)) return false
  // Bỏ chữ trong ngoặc kép và tên việc có sẵn: "và", "xoá" trong tên không phải lệnh
  const bare = maskTitles(f, ctx).replace(/["“«][^"”»]*["”»]/g, (s) => '_'.repeat(s.length))
  const create = CREATE_RE.exec(bare)
  const rest = create ? bare.slice(create.index + create[0].length) : ''
  if (create && NEXT_CREATE_RE.test(rest)) return true
  const tasks = codesIn(f, ctx).tasks.length + (bare.match(/_{3,}/g)?.length ?? 0)
  // Xoá nhiều việc cùng lúc thì code đọc được sẵn
  if (tasks > 1 && UPDATE_RE.test(bare)) return true
  return tasks > 0 && !!create && (NEXT_ACTION_RE.test(rest) || UPDATE_RE.test(bare.slice(0, create.index)) || DELETE_RE.test(bare.slice(0, create.index)))
}

const PRIORITIES = ['high', 'medium', 'low']
const STATUSES = ['todo', 'doing', 'review', 'done']
const isDay = (s: unknown) => typeof s === 'string' && (s === '' || /^\d{4}-\d{2}-\d{2}$/.test(s))

/** Kiểm lại khuôn lệnh máy chủ trả về trước khi hiện thẻ (máy chủ đã soát nội dung với dữ liệu thật). */
export function toTaskCommand(raw: unknown): TaskCommand | null {
  if (!raw || typeof raw !== 'object') return null
  const c = raw as Record<string, unknown>
  if (c.kind === 'create') {
    if (typeof c.title !== 'string' || !c.title.trim() || !isDay(c.due ?? '')) return null
    return {
      kind: 'create',
      title: c.title.trim().slice(0, 200),
      projectId: typeof c.projectId === 'string' ? c.projectId : null,
      due: typeof c.due === 'string' ? c.due : '',
      priority: (PRIORITIES.includes(String(c.priority)) ? c.priority : 'medium') as TaskPriority,
      assigneeId: typeof c.assigneeId === 'string' ? c.assigneeId : null,
    }
  }
  if (c.kind === 'update') {
    const ch = c.changes as Record<string, unknown> | undefined
    if (typeof c.taskId !== 'string' || !ch || typeof ch !== 'object') return null
    const changes: TaskChanges = {}
    if (typeof ch.title === 'string' && ch.title.trim()) changes.title = ch.title.trim().slice(0, 200)
    if (typeof ch.due === 'string' && isDay(ch.due)) changes.due = ch.due
    if (PRIORITIES.includes(String(ch.priority))) changes.priority = ch.priority as TaskPriority
    if (STATUSES.includes(String(ch.status))) changes.status = ch.status as TaskStatus
    if ('assigneeId' in ch && (ch.assigneeId === null || typeof ch.assigneeId === 'string')) changes.assigneeId = ch.assigneeId as string | null
    return Object.keys(changes).length ? { kind: 'update', taskId: c.taskId, changes } : null
  }
  if (c.kind === 'delete') {
    const ids = Array.isArray(c.taskIds) ? c.taskIds.filter((x): x is string => typeof x === 'string') : []
    return ids.length ? { kind: 'delete', taskIds: ids } : null
  }
  return null
}
