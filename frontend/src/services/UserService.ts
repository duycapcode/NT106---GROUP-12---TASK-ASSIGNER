import {getClient} from '@/features/auth/services/supabaseAuthService'
import { apiFetch } from '@/features/auth/services/api'

export async function getMyProfile() {
  const me = await apiFetch('/users/me')

  return {
    UserId: me.userId,
    Username: me.username
  }
}

export interface DirectoryUser {
  userId: string
  username: string
}

/** Danh bạ người dùng thật qua ASP.NET Core (không có email). */
export function searchUsers(q = '', signal?: AbortSignal): Promise<DirectoryUser[]> {
  const params = new URLSearchParams({ limit: '50' })
  const keyword = q.trim()
  if (keyword) params.set('q', keyword)
  return apiFetch(`/users?${params}`, signal ? { signal } : {})
}

export async function updateMyName(name: string) {
  const supabase = getClient()

  const {
    data: { user },
    error: authError,
  } = await supabase.auth.getUser()

  if (authError) throw authError
  if (!user) throw new Error('Bạn chưa đăng nhập.')

  const { data, error } = await supabase
    .from('Users')
    .update({ Username: name })
    .eq('UserId', user.id)
    .select('UserId, Username')
    .single()

  if (error) throw error
  if (data.UserId !== user.id || data.Username !== name) {
    throw new Error('Supabase chưa xác nhận tên mới. Hãy kiểm tra lại dữ liệu trong bảng Users.')
  }

  return data
}
