import {
  createClient,
  type SupabaseClient,
  type Session,
  type User as SupabaseUser,
} from '@supabase/supabase-js'

import { AuthError } from './AuthError'
import type { AuthService } from './AuthService'
import type { AuthSession, User } from '@/features/auth/types'

let client: SupabaseClient | undefined
let rememberSession = true
let passwordRecoveryActive = false

const RECOVERY_KEY = 'taskflow:password-recovery'

export function getClient(): SupabaseClient {
  if (client) return client

  const url = import.meta.env.VITE_SUPABASE_URL?.trim()
  const key =
	import.meta.env.VITE_SUPABASE_PUBLISHABLE_KEY?.trim() || import.meta.env.VITE_SUPABASE_ANON_KEY?.trim()
  if (!url || !key) {
	throw new AuthError('Chưa cấu hình Supabase. Hãy điền VITE_SUPABASE_URL và publishable/anon key trong tệp .env.local.')
  }

  const storage = {
	getItem(key: string) {
	  const localValue = localStorage.getItem(key)
	  if (localValue) {
		rememberSession = true
		return localValue
	  }
	  const sessionValue = sessionStorage.getItem(key)
	  if (sessionValue) rememberSession = false
	  return sessionValue
	},
	setItem(key: string, value: string) {
	  const target = rememberSession ? localStorage : sessionStorage
	  const other = rememberSession ? sessionStorage : localStorage
	  other.removeItem(key)
	  target.setItem(key, value)
	},
	removeItem(key: string) {
	  localStorage.removeItem(key)
	  sessionStorage.removeItem(key)
	},
  }

  client = createClient(url, key, {
	auth: {
	  storage,
	  persistSession: true,
	  autoRefreshToken: true,
	  detectSessionInUrl: true,
	},
  })
  return client
}

function toUser(user: SupabaseUser): User {
  const email = user.email ?? ''
  const username = user.user_metadata.username
  return {
	id: user.id,
	username: typeof username === 'string' && username ? username : email.split('@')[0] || 'user',
	email,
	createdAt: user.created_at,
  }
}

function toSession(session: Session | null): AuthSession | null {
  if (!session) return null
  return { token: session.access_token, user: toUser(session.user), isGuest: false }
}

function throwAuthError(error: { message: string; code?: string }, field?: string): never {
  const messages: Record<string, { message: string; field?: string }> = {
	invalid_credentials: { message: 'Email hoặc mật khẩu không đúng.' },
	email_not_confirmed: { message: 'Email chưa được xác nhận. Hãy kiểm tra hộp thư của bạn hoặc gửi lại email xác nhận.', field: 'email' },
	user_already_exists: { message: 'Email này đã được đăng kí. Hãy đăng nhập hoặc khôi phục mật khẩu.', field: 'email' },
	weak_password: { message: 'Mật khẩu chưa đủ mạnh.', field: 'password' },
	same_password: { message: 'Mật khẩu mới không được trùng mật khẩu hiện tại.', field: 'password' },
	over_email_send_rate_limit: { message: 'Bạn vừa gửi yêu cầu email quá nhanh. Hãy thử lại sau ít phút.' },
	email_address_invalid: { message: 'Địa chỉ email không hợp lệ.', field: 'email' },
	otp_expired: { message: 'Liên kết xác nhận đã hết hạn hoặc đã được sử dụng.' },
	signup_disabled: { message: 'Hệ thống đang tạm khóa đăng kí tài khoản mới.' },
  }
  const mapped = error.code ? messages[error.code] : undefined
  throw new AuthError(mapped?.message ?? error.message, mapped?.field ?? field)
}

function isRecoveryActive(): boolean {
  return passwordRecoveryActive || sessionStorage.getItem(RECOVERY_KEY) === 'true'
}

function setRecoveryActive(active: boolean): void {
  passwordRecoveryActive = active
  if (active) sessionStorage.setItem(RECOVERY_KEY, 'true')
  else sessionStorage.removeItem(RECOVERY_KEY)
}
const initialHash = new URLSearchParams(window.location.hash.slice(1))
const initialSearch = new URLSearchParams(window.location.search)
if (initialHash.get('type') === 'recovery' || initialSearch.get('type') === 'recovery') setRecoveryActive(true)
export const initialUrlError: string | null = initialHash.get('error_code') ?? initialSearch.get('error_code')

function createId(): string {
  return typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function'
	? crypto.randomUUID()
	: `${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 10)}`
}

export const supabaseAuthService: AuthService = {
  async login(payload) {
	if (!payload.username.includes('@')) {
	  throw new AuthError('Hãy nhập địa chỉ email đã đăng kí.', 'username')
	}
	rememberSession = payload.remember
	const { data, error } = await getClient().auth.signInWithPassword({
	  email: payload.username.trim(),
	  password: payload.password,
	})
	if (error) throwAuthError(error)
	const session = toSession(data.session)
	if (!session) throw new AuthError('Không tạo được phiên đăng nhập. Hãy thử lại.')
	return session
  },

  async loginAsGuest() {
	const user: User = {
	  id: `guest-${createId()}`,
	  username: 'Khách',
	  email: '',
	  createdAt: new Date().toISOString(),
	}
	return { token: `guest.${createId()}`, user, isGuest: true }
  },

  async register(payload) {
	const { data, error } = await getClient().auth.signUp({
	  email: payload.email.trim(),
	  password: payload.password,
	  options: {
		data: { username: payload.username.trim() },
		emailRedirectTo: `${window.location.origin}/login?status=email-confirmed`,
	  },
	})
	if (error) throwAuthError(error, 'email')
	if (!data.user) throw new AuthError('Không tạo được tài khoản. Hãy thử lại.')
	if (Array.isArray(data.user.identities) && data.user.identities.length === 0) {
	  throw new AuthError('Email này đã được đăng kí. Hãy đăng nhập hoặc khôi phục mật khẩu.', 'email')
	}
	const session = toSession(data.session)
	return {
	  user: toUser(data.user),
	  needsEmailConfirmation: !session,
	  session,
	}
  },

  async resendConfirmationEmail(email) {
	const { error } = await getClient().auth.resend({
	  type: 'signup',
	  email: email.trim(),
	  options: {
		emailRedirectTo: `${window.location.origin}/login?status=email-confirmed`,
	  },
	})
	if (error) throwAuthError(error)
  },

  async requestPasswordReset(email) {
	const { error } = await getClient().auth.resetPasswordForEmail(email, {
	  redirectTo: `${window.location.origin}/reset-password`,
	})
	if (error) throwAuthError(error)
	return {}
  },

  async verifyResetToken(token) {
	if (token) {
	  const { data, error } = await getClient().auth.verifyOtp({ token_hash: token, type: 'recovery' })
	  if (error || !data.session) return false
	  setRecoveryActive(true)
	  return true
	}

	const { data, error } = await getClient().auth.getSession()
	if (error || !data.session) return false
	return isRecoveryActive()
  },

  async resetPassword({ password }) {
	if (!isRecoveryActive()) {
	  throw new AuthError('Liên kết khôi phục không hợp lệ hoặc đã hết hạn. Hãy gửi yêu cầu mới.')
	}
	const supabase = getClient()
	const { error } = await supabase.auth.updateUser({ password })
	if (error) throwAuthError(error, 'password')
	const { error: signOutError } = await supabase.auth.signOut()
	setRecoveryActive(false)
	if (signOutError) throwAuthError(signOutError)
  },

  async changePassword({ currentPassword, newPassword }) {
	const supabase = getClient()
	const { data: sessionData, error: sessionError } = await supabase.auth.getSession()
	if (sessionError) throwAuthError(sessionError)
	const email = sessionData.session?.user.email
	if (!email) {
	  throw new AuthError('Không xác định được email của tài khoản đang đăng nhập.')
	}

	const { error: verifyError } = await supabase.auth.signInWithPassword({
	  email,
	  password: currentPassword,
	})
	if (verifyError) {
	  if (verifyError.code === 'invalid_credentials') {
		throw new AuthError('Mật khẩu hiện tại không đúng.', 'currentPassword')
	  }
	  throwAuthError(verifyError)
	}

	const { error: updateError } = await supabase.auth.updateUser({ password: newPassword })
	if (updateError) throwAuthError(updateError, 'password')
  },

  async logout(token) {
	setRecoveryActive(false)
	if (token.startsWith('guest.')) return
	const { error } = await getClient().auth.signOut()
	if (error) throwAuthError(error)
  },

  async restoreSession() {
	const { data, error } = await getClient().auth.getSession()
	if (error) throwAuthError(error)
	return toSession(data.session)
  },

  subscribe(listener) {
	const { data } = getClient().auth.onAuthStateChange((event, session) => {
	  if (event === 'PASSWORD_RECOVERY') setRecoveryActive(true)
	  if (event === 'SIGNED_OUT') setRecoveryActive(false)
	  listener(toSession(session))
	})
	return () => data.subscription.unsubscribe()
  },
}