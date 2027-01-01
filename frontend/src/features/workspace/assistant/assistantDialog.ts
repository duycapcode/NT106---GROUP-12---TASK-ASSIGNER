import { fold, findAssignee, findDue, findPriority, findProject, findRange, findStart, findUnknownPerson, unknownNote, unwrap, type CommandContext, type CreateCommand } from './assistantActions'

/* =============================================================
 * Hiểu các câu nối tiếp một thẻ đang chờ: "tạo đi", "thôi", "hạn là chủ nhật", "thêm lịch ôn thi chưa".
 * Code đọc những câu này vì model nhỏ hay quên đang nói về thẻ nào. Toàn hàm thuần để dễ test.
 * ============================================================= */

const plain = (text: string) => fold(unwrap(text)).replace(/[^\p{L}\p{N}\s]+/gu, ' ').replace(/\s+/g, ' ').trim()

const YES_WORDS = new Set(
  'ok oke okay uh um dong y xac nhan tu tao lam them luu luon di nhe nha giup minh toi cho hay cu viec do nay no roi ban duoc the gui chia moi'.split(' '),
)

/**
 * 'explicit': nói rõ là làm ("tự tạo đi", "xác nhận"); 'bare': chỉ đồng ý ("ok"), chỉ tính khi thẻ vừa hiện.
 * Cả câu phải toàn chữ đồng ý; "đừng tạo", "tôi tự làm", câu hỏi thì không phải.
 */
export function agreement(text: string): 'explicit' | 'bare' | null {
  if (/\?\s*$/.test(text)) return null
  const p = plain(text.replace(/đúng/giu, 'ok'))
  if (!p || /^(toi|minh)\b/.test(p) || !p.split(' ').every((w) => YES_WORDS.has(w))) return null
  if (/\b(tao|xac nhan|luu|them|gui|chia|moi)\b/.test(p)) return 'explicit'
  return /\b(ok|oke|okay|dong y|lam|uh|um|duoc)\b/.test(p) ? 'bare' : null
}

/** "hoàn tác", "khôi phục việc vừa xoá", "undo" */
export const asksUndo = (text: string) => /^(?:(?:ban|hay|giup|minh|toi|cho|oi) )*(?:hoan tac|undo|khoi phuc|phuc hoi)\b/.test(plain(text)) && plain(text).length < 60 && !/\b(han|thu \d|chu nhat)\b/.test(plain(text))

/** Đáp ngắn cho thẻ xoá đang chờ: "có", "ừ", "vâng", "xoá đi" */
export const saysYesDelete = (text: string) =>
  !/\?\s*$/.test(text) && /^(?:(?:co|u|vang|da|ok|oke|dong y|chac|chac chan|dung|xoa|xac nhan) ?)+(?:(?:di|luon|nhe|nha|a|roi|no) ?)*$/.test(plain(text.replace(/đúng/giu, 'dung')))

const NUMBERS: Record<string, number> = { mot: 1, nhat: 1, dau: 1, hai: 2, nhi: 2, ba: 3, bon: 4, tu: 4, nam: 5, sau: 6, bay: 7, tam: 8, chin: 9 }

/** Chọn trong danh sách đã đánh số: "1", "số 2", "cái thứ hai", "cái cuối", "cả hai". Trả vị trí (từ 0); null nếu không phải câu chọn. */
export function pickChoice(text: string, count: number): number[] | null {
  const p = plain(text)
  if (/^(?:xoa |sua |doi |lay |chon )?(?:ca (?:hai|ba|bon|\d)|tat ca|het|ca)(?: (?:di|luon|nhe|nha|viec|cai|deu|het))*$/.test(p)) return [...Array(count).keys()]
  if (/^(?:viec |cai |chon |lay )*cuoi(?: cung)?(?: di| nhe)*$/.test(p)) return [count - 1]
  const m = /^(?:(?:xoa|sua|doi|chon|lay|viec|cai|so|thu|dong)\s+)*(\d+|mot|nhat|dau|hai|nhi|ba|bon|tu|nam|sau|bay|tam|chin)(?: (?:tien|di|nhe|nha|do|a|giup minh))*$/.exec(p)
  const n = m ? (NUMBERS[m[1]] ?? Number(m[1])) : 0
  return n >= 1 && n <= count ? [n - 1] : null
}

export function isCancel(text: string): boolean {
  return /^(thoi|huy|bo di|bo qua|khong|khong can|khong tao|dung tao|khoan|khoi)( (thoi|huy|khoi|bo|di|nua|nhe|nha|da|can|tao|viec|the|nay|do))*$/.test(plain(text))
}

/** AI chat nhận ra đây là lời nhờ làm: nó trả lời đúng chữ CẦN_LÀM (xem BuildSystemPrompt) để chuyển sang đường lệnh. */
export const wantsAction = (answer: string) => /can[_ ]lam\b/.test(fold(answer)) && answer.trim().length < 40
/** Đang nhận dần chữ CẦN_LÀM: chưa hiện ra */
export const isActionMark = (part: string) => !!part.trim() && 'can_lam'.startsWith(fold(part).trim().replace(' ', '_').slice(0, 7))

/** "nhóm có ai", "nhóm CNtest gồm những ai", "thành viên nhóm", "nhóm mình có mấy người" */
export const asksMembers = (text: string) => {
  const p = plain(text)
  return p.length < 80 && /\b(nhom|group)\b/.test(p) && !/\b(viec|task|lam|ranh|tre|han|online|them|moi)\b/.test(p)
    && /\b(co|gom|co nhung|gom nhung|nhung)\s+ai\b|\bthanh vien\b|\b(may|bao nhieu)\s+(nguoi|thanh vien)\b|\bai\s+(o |dang o )?trong\b/.test(p)
}

/**
 * Phần chat không làm được gì, nên các câu này của AI là hứa suông: 'claim' nói đã làm ("Mình đã tạo công việc…"),
 * 'offer' hỏi để làm ("Bạn muốn mình tạo…?", "Bạn muốn giao cho ai?").
 */
export function emptyPromise(answer: string): 'claim' | 'offer' | null {
  const f = fold(answer)
  if (wantsAction(answer)) return 'offer'
  if (/\b(minh|toi|em)\s+(?:da|vua|vua moi)\s+(?:tao|them|xoa|sua|doi|giao|gui|dat|cap nhat|len lich|moi|ghi|danh dau|chuyen|luu)\b|^\s*(?:da|vua)\s+(?:tao|them|xoa|sua|doi|giao|gui|cap nhat|luu)\b/.test(f)) return 'claim'
  const act = '(?:tao|them|xoa|sua|doi|giao|gui|dat|len lich|cap nhat|moi|luu)'
  return new RegExp(String.raw`\b(?:ban|co)\s+(?:co\s+)?(?:muon|can)\s+(?:minh\s+|toi\s+|em\s+)?(?:giup\s+)?${act}\b[^?]*\?|\b(?:minh|toi|em)\s+${act}\b[^?.]*\b(?:nhe|khong|chu|phai khong)\s*\?|\bten (?:cong )?viec\b[^?]*\bgi\b[^?]*\?`).test(f) ? 'offer' : null
}

/** "chưa thấy", "có thấy đâu": người dùng không thấy việc vừa nói tới */
export const saysMissing = (text: string) =>
  /^(?:(?:minh|toi|em|sao|van|co|van con) )*(?:chua|khong|ko|k|dau)\s*(?:co )?(?:thay|co|hien)?(?: (?:gi|dau|ca|het|viec|no|nao|ma|day|a|trong|danh sach|cong viec|muc))*$/.test(plain(text)) && /\b(thay|hien|dau)\b/.test(plain(text))

/** "thêm lịch ôn thi chưa?" → "ôn thi"; "tạo chưa" → "". null: không phải câu hỏi đã làm chưa. */
export function askedIfDone(text: string): string | null {
  const s = unwrap(text).replace(/[\s?.!]+$/, '')
  const f = fold(s)
  const m = /^(?:(?:ban|da|the)\s+)*(?:tao|them|luu|ghi)\b(?:\s+(?:cong viec|viec|task|lich))?\s*(.*?)\s*\b(?:xong chua|duoc chua|roi chua|chua)$/.exec(f)
  if (!m || /\btf\s*-?\s*\d/.test(f)) return null
  const at = m[1] ? f.lastIndexOf(m[1]) : 0
  return m[1] ? s.slice(at, at + m[1].length).trim() : ''
}

/** Câu trỏ lại việc đang nói: "việc đó", "nó", "ôn thi đó". Trả phần tên ("ôn thi"), "" nếu chỉ là đại từ. */
export function pointsAt(text: string): string | null {
  const p = plain(text)
  if (/^(no|cai do|viec (do|nay|vua tao|vua roi|moi tao))$/.test(p)) return ''
  const m = /^(?:(?:cai |cong )?viec )?(.+?)(?: (?:do|nay|vua tao|vua roi|moi tao|ay|a))?$/.exec(p)
  return m ? m[1] : null
}

/** "xong rồi", "đánh dấu xong" / "xoá nó đi" nói về việc đang nhắc tới. */
export const saysDone = (text: string) => /^(?:(?:danh dau|chuyen|da|no|viec do|la|sang) )*(?:xong|lam xong|hoan thanh|hoan tat)(?: roi| nhe| di)*$/.test(plain(text))
export const saysDeleteIt = (text: string) => /^(?:xoa|xoa bo|bo) (?:no|(?:cai )?viec (?:do|nay|vua tao|vua roi|moi tao))(?: di| nhe| giup minh)*$/.test(plain(text))

const FILLER_RE = /^(?:(?:a|u|um|uh|ok|oke|the|thi|ma|va|nham|voi|doi|sua|chuyen|dat|cho no|lai)\s+)+/
const ASK_RE = /\?\s*$|\b(gi|nao|may|bao nhieu|bao gio|sao|chua|khong)\b/

/** Câu ngắn bổ sung cho việc đang soạn: "hạn là chủ nhật", "giao cho Huy", "ưu tiên cao", "nhóm test public", "tên là …". */
export function amendCreate(text: string, command: CreateCommand, ctx: CommandContext): { command: CreateCommand; note?: string } | null {
  const raw = unwrap(text)
  const f0 = fold(raw)
  if (f0.length > 120 || (ASK_RE.test(f0) && !/\bkhong giao\b/.test(f0)) || /\btf\s*-?\s*\d/.test(f0)) return null
  const skip = FILLER_RE.exec(f0)?.[0].length ?? 0
  const s = raw.slice(skip)
  const f = f0.slice(skip)

  const name = /^(?:ten(?: viec)?|tieu de)\s*(?:la|thanh|:)?\s+/.exec(f)
  if (name) {
    const title = s.slice(name[0].length).replace(/^(là|thành)\s+/iu, '').trim()
    return title.length >= 2 ? { command: { ...command, title: title.slice(0, 200) } } : null
  }
  const range = findRange(f, ctx.today!)
  const begin = range?.start ?? findStart(f, ctx.today!)
  const due = range?.due ?? findDue(begin && 'rest' in begin ? (begin.rest as string) : f, ctx.today!)
  const who = findAssignee(f, ctx)
  const unknown = who ? null : findUnknownPerson(s, f)
  const project = findProject(f, ctx.projects)
  const pr = findPriority(f)
  // Chỉ một chữ "tôi" hay đúng một tên người: người làm
  if (!who && !project && !due && !pr && !begin) {
    const bare = plain(raw).replace(/^(?:cho|giao cho|giao|la)\s+/, '')
    const only = /^(toi|minh|em|tui|tao|t|chinh toi|chinh minh|ban than toi)$/.test(bare)
      ? ctx.me
      : ctx.people.filter((p) => [p.name, ...(p.aliases ?? [])].some((n) => plain(n) === bare)).map((p) => p.id)
    const id = typeof only === 'string' ? only : only.length === 1 ? only[0] : null
    if (id) return { command: { ...command, assigneeId: id } }
  }
  // Câu phải mở đầu bằng chính phần bổ sung; "tối nay ăn gì với Huy" hay một câu kể dài thì không phải
  if (![begin?.at, due?.at, who?.at, unknown?.at, project?.at, pr?.at].includes(0)) return null
  return {
    command: {
      ...command,
      due: due?.value ?? command.due,
      ...(begin && { start: begin.value }),
      assigneeId: who ? who.value : unknown ? null : command.assigneeId,
      projectId: project?.value ?? command.projectId,
      priority: pr?.value ?? command.priority,
    },
    note: unknown ? unknownNote(unknown.value) : undefined,
  }
}
