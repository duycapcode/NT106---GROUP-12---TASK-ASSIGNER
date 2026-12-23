import { fold, findAssignee, findDue, findPriority, findProject, findRange, findUnknownPerson, unknownNote, unwrap, type CommandContext, type CreateCommand } from './assistantActions'

/* =============================================================
 * Hiểu các câu nối tiếp một thẻ đang chờ: "tạo đi", "thôi", "hạn là chủ nhật", "thêm lịch ôn thi chưa".
 * Code đọc những câu này vì model nhỏ hay quên đang nói về thẻ nào. Toàn hàm thuần để dễ test.
 * ============================================================= */

const plain = (text: string) => fold(unwrap(text)).replace(/[^\p{L}\p{N}\s]+/gu, ' ').replace(/\s+/g, ' ').trim()

const YES_WORDS = new Set(
  'ok oke okay uh um dong y xac nhan tu tao lam them luu luon di nhe nha giup minh toi cho hay cu viec do nay no roi ban duoc the'.split(' '),
)

/**
 * 'explicit': nói rõ là làm ("tự tạo đi", "xác nhận"); 'bare': chỉ đồng ý ("ok"), chỉ tính khi thẻ vừa hiện.
 * Cả câu phải toàn chữ đồng ý; "đừng tạo", "tôi tự làm", câu hỏi thì không phải.
 */
export function agreement(text: string): 'explicit' | 'bare' | null {
  if (/\?\s*$/.test(text)) return null
  const p = plain(text.replace(/đúng/giu, 'ok'))
  if (!p || /^(toi|minh)\b/.test(p) || !p.split(' ').every((w) => YES_WORDS.has(w))) return null
  if (/\b(tao|xac nhan|luu|them)\b/.test(p)) return 'explicit'
  return /\b(ok|oke|okay|dong y|lam|uh|um|duoc)\b/.test(p) ? 'bare' : null
}

export function isCancel(text: string): boolean {
  return /^(thoi|huy|bo di|bo qua|khong|khong can|khong tao|dung tao|khoan|khoi)( (thoi|huy|khoi|bo|di|nua|nhe|nha|da|can|tao|viec|the|nay|do))*$/.test(plain(text))
}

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
  const due = range?.due ?? findDue(f, ctx.today!)
  const who = findAssignee(f, ctx)
  const unknown = who ? null : findUnknownPerson(s, f)
  const project = findProject(f, ctx.projects)
  const pr = findPriority(f)
  // Câu phải mở đầu bằng chính phần bổ sung; "tối nay ăn gì với Huy" hay một câu kể dài thì không phải
  if (![range?.start.at, due?.at, who?.at, unknown?.at, project?.at, pr?.at].includes(0)) return null
  return {
    command: {
      ...command,
      due: due?.value ?? command.due,
      ...(range && { start: range.start.value }),
      assigneeId: who ? who.value : unknown ? null : command.assigneeId,
      projectId: project?.value ?? command.projectId,
      priority: pr?.value ?? command.priority,
    },
    note: unknown ? unknownNote(unknown.value) : undefined,
  }
}
