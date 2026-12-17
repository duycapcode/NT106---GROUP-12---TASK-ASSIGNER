import { computed, shallowRef } from 'vue'
import { authService } from '@/features/auth/services'
import { chatRealtime } from '@/services/ChatRealtimeService'
import type {
  AuthSession,
  ChangePasswordPayload,
  LoginPayload,
  RegisterPayload,
  RegisterResult,
  ResetPasswordPayload,
} from '@/features/auth/types'

const SESSION_KEY = 'taskflow:session'

/** Trạng thái dùng chung toàn app (singleton theo module). */
const session = shallowRef<AuthSession | null>(null)
let unsubscribeFromAuthService: (() => void) | undefined

function isAuthSession(value: unknown): value is AuthSession {
  if (!value || typeof value !== 'object') return false
  const candidate = value as Record<string, unknown>
  const user = candidate.user as Record<string, unknown> | null | undefined
  return (
    typeof candidate.token === 'string' &&
    typeof candidate.isGuest === 'boolean' &&
    !!user &&
    typeof user.id === 'string' &&
    typeof user.username === 'string'
  )
}

function readSession(storage: Storage): AuthSession | null {
  try {
    const raw = storage.getItem(SESSION_KEY)
    if (!raw) return null
    const parsed: unknown = JSON.parse(raw)
    return isAuthSession(parsed) ? parsed : null
  } catch {
    return null
  }
}

function clearStoredSession(): void {
  for (const storage of [localStorage, sessionStorage]) {
    try {
      storage.removeItem(SESSION_KEY)
    } catch {
      /* trình duyệt chặn storage: bỏ qua */
    }
  }
}

/** "Ghi nhớ tôi" → localStorage (giữ sau khi đóng trình duyệt); ngược lại → sessionStorage. */
function saveSession(next: AuthSession, remember: boolean): void {
  clearStoredSession()
  try {
    ;(remember ? localStorage : sessionStorage).setItem(SESSION_KEY, JSON.stringify(next))
  } catch {
    /* không lưu được thì phiên chỉ tồn tại trong bộ nhớ */
  }
  session.value = next
}

/** Gọi một lần khi khởi động app, trước khi router chạy guard. */
export async function restoreSession(): Promise<void> {
  const storedSession = readSession(localStorage) ?? readSession(sessionStorage)
  if (storedSession?.isGuest) {
    clearStoredSession()
  }
  if (!authService.restoreSession) {
    session.value = storedSession?.isGuest ? null : storedSession
    return
  }

  unsubscribeFromAuthService?.()
  try {
    unsubscribeFromAuthService = authService.subscribe?.((next) => {
      if (next && !next.isGuest) {
        session.value = next
      } else {
        clearStoredSession()
        session.value = null
      }
    })
    const restored = await authService.restoreSession()
    session.value = restored && !restored.isGuest ? restored : null
  } catch {
    session.value = null
  }
}

export function useAuth() {
  const user = computed(() => session.value?.user ?? null)
  const isAuthenticated = computed(() => session.value !== null && !session.value.isGuest)
  const isGuest = computed(() => session.value?.isGuest ?? false)

  async function login(payload: LoginPayload): Promise<void> {
    const next = await authService.login({ ...payload, username: payload.username.trim() })
    saveSession(next, payload.remember)
  }

  async function loginAsGuest(): Promise<void> {
    throw new Error('Chế độ Khách đã bị tắt. Vui lòng đăng nhập hoặc đăng kí tài khoản.')
  }

  async function register(payload: RegisterPayload): Promise<RegisterResult> {
    const result = await authService.register(payload)
    if (result.session) {
      saveSession(result.session, true)
    }
    return result
  }

  async function resendConfirmationEmail(email: string): Promise<void> {
    if (!authService.resendConfirmationEmail) {
      throw new Error('Tính năng gửi lại email xác nhận chưa khả dụng.')
    }
    await authService.resendConfirmationEmail(email.trim())
  }

  function requestPasswordReset(email: string) {
    return authService.requestPasswordReset(email.trim())
  }

  function verifyResetToken(token: string) {
    return authService.verifyResetToken(token)
  }

  function resetPassword(payload: ResetPasswordPayload) {
    return authService.resetPassword(payload)
  }

  async function changePassword(payload: ChangePasswordPayload): Promise<void> {
    if (!authService.changePassword) {
      throw new Error('Tính năng đổi mật khẩu chưa khả dụng.')
    }
    await authService.changePassword(payload)
  }

  async function logout(): Promise<void> {
    const token = session.value?.token
    chatRealtime.disconnect()
    if (token) await authService.logout(token).catch(() => undefined)
    clearStoredSession()
    session.value = null
  }

  return {
    user,
    isAuthenticated,
    isGuest,
    login,
    loginAsGuest,
    register,
    resendConfirmationEmail,
    requestPasswordReset,
    verifyResetToken,
    resetPassword,
    changePassword,
    logout,
  }
}
