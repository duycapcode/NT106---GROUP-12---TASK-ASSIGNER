import { API_ORIGIN, apiFetch } from '@/features/auth/services/api'
import { toTaskCommand, type ServerCommandResult } from './assistantActions'
import { getClient } from '@/features/auth/services/supabaseAuthService'
import { todayISO } from '../utils/format'

/* =============================================================
 * Gọi POST /api/ai/chat và đọc câu trả lời dần từng đoạn (stream).
 * Không dùng apiFetch vì hàm đó đọc cả câu trả lời dạng JSON một lần.
 * ============================================================= */

const API_BASE_URL = `${API_ORIGIN}/api`

export interface ChatTurn {
  role: 'user' | 'assistant'
  content: string
}

export class AssistantError extends Error {
  constructor(
    message: string,
    readonly status?: number,
  ) {
    super(message)
  }
}

export interface StreamChatInput {
  messages: ChatTurn[]
  context: string
  userName: string
  signal?: AbortSignal
  onChunk: (text: string) => void
}

export async function streamChat({ messages, context, userName, signal, onChunk }: StreamChatInput): Promise<void> {
  const { data } = await getClient().auth.getSession()
  const token = data.session?.access_token
  if (!token) throw new AssistantError('login')

  let res: Response
  try {
    res = await fetch(`${API_BASE_URL}/ai/chat`, {
      method: 'POST',
      signal,
      headers: { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json' },
      body: JSON.stringify({ messages, context, today: todayISO(), userName }),
    })
  } catch (e) {
    if (e instanceof DOMException && e.name === 'AbortError') throw e
    throw new AssistantError('network')
  }

  if (!res.ok || !res.body) {
    let detail = ''
    try {
      detail = ((await res.json()) as { error?: string }).error ?? ''
    } catch {
      /* không phải JSON */
    }
    throw new AssistantError(detail, res.status)
  }

  const reader = res.body.getReader()
  const decoder = new TextDecoder()
  for (;;) {
    const { done, value } = await reader.read()
    if (done) break
    const text = decoder.decode(value, { stream: true })
    if (text) onChunk(text)
  }
  const rest = decoder.decode()
  if (rest) onChunk(rest)
}

/**
 * Nhờ backend nạp sẵn model vào RAM (khoảng 20 giây trên CPU) trong lúc người dùng còn đang đọc
 * hay gõ câu hỏi. Không chờ, không báo lỗi: hỏng thì câu hỏi đầu chỉ chậm hơn thôi.
 */
export async function warmUp(context: string, userName: string): Promise<void> {
  try {
    const { data } = await getClient().auth.getSession()
    const token = data.session?.access_token
    if (!token) return
    await fetch(`${API_BASE_URL}/ai/warmup`, {
      method: 'POST',
      headers: { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json' },
      body: JSON.stringify({ context, today: todayISO(), userName }),
    })
  } catch {
    /* bỏ qua */
  }
}

/** Đổi lỗi thành câu người dùng đọc hiểu được. */
export function describeAssistantError(e: unknown): string {
  if (e instanceof AssistantError) {
    if (e.message === 'login') return 'Cần đăng nhập bằng tài khoản thật để hỏi AI. Các nút hỏi nhanh vẫn dùng được.'
    if (e.message === 'network') return 'Không kết nối được máy chủ. Hãy kiểm tra backend đã chạy chưa.'
    switch (e.status) {
      case 401:
        return 'Phiên đăng nhập đã hết hạn. Hãy đăng nhập lại.'
      case 409:
        return 'Mình đang trả lời câu trước của bạn, chờ chút nhé.'
      case 503:
        return 'Không kết nối được AI. Hãy mở Ollama rồi hỏi lại.'
      case 400:
        return 'Câu hỏi chưa hợp lệ, hãy thử viết lại.'
    }
  }
  return 'Mình chưa trả lời được lúc này. Hãy thử lại sau.'
}

/**
 * AI Function Calling: máy chủ cho model chọn công cụ (tạo / sửa / giao / xoá việc) rồi soát tham số với DB.
 * Trả lệnh chờ xác nhận, câu hỏi lại, hoặc notCommand (câu hỏi thường, để trợ lý trả lời như chat).
 */
export async function runAiCommand(text: string, history: string[], signal?: AbortSignal): Promise<ServerCommandResult> {
  let res: Record<string, unknown> | null
  try {
    res = (await apiFetch('/ai/command', {
      method: 'POST',
      signal,
      body: JSON.stringify({ text, history: history.slice(-4), today: todayISO() }),
    })) as Record<string, unknown> | null
  } catch (e) {
    // Đổi về AssistantError để describeAssistantError báo đúng lý do (chưa đăng nhập, mất mạng, AI chưa chạy…)
    const status = (e as { status?: unknown } | null)?.status
    if (typeof status === 'number') throw new AssistantError('http', status)
    if (e instanceof TypeError) throw new AssistantError('network')
    if (/đăng nhập|login|session/i.test(String((e as Error)?.message))) throw new AssistantError('login')
    throw e
  }
  return {
    command: toTaskCommand(res?.command),
    reply: typeof res?.reply === 'string' ? res.reply : null,
    tool: typeof res?.tool === 'string' ? res.tool : null,
    notCommand: res?.notCommand === true,
    note: typeof res?.note === 'string' ? res.note : null,
  }
}
