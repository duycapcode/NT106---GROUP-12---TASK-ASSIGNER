import type {
  AuthSession,
  ChangePasswordPayload,
  LoginPayload,
  PasswordResetRequestResult,
  RegisterPayload,
  RegisterResult,
  ResetPasswordPayload,
} from '@/features/auth/types'

/** Hợp đồng chung: giao diện chỉ phụ thuộc vào interface này, không phụ thuộc vào cách cài đặt. */
export interface AuthService {
  login(payload: LoginPayload): Promise<AuthSession>
  loginAsGuest(): Promise<AuthSession>
  register(payload: RegisterPayload): Promise<RegisterResult>
  resendConfirmationEmail?(email: string): Promise<void>
  requestPasswordReset(email: string): Promise<PasswordResetRequestResult>
  verifyResetToken(token: string): Promise<boolean>
  resetPassword(payload: ResetPasswordPayload): Promise<void>
  changePassword?(payload: ChangePasswordPayload): Promise<void>
  logout(token: string): Promise<void>
  restoreSession?(): Promise<AuthSession | null>
  subscribe?(listener: (session: AuthSession | null) => void): () => void
}
