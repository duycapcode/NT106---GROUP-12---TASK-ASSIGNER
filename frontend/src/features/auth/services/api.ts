import { getClient } from '@/features/auth/services/supabaseAuthService'

const API_BASE_URL = 'http://localhost:7000/api'

export async function apiFetch(endpoint: string, options: RequestInit = {}) {
    // 1. Lấy session hiện tại từ Supabase
    const { data: sessionData, error } = await getClient().auth.getSession()

    if (error) {
        throw error
    }

    // 2. Lấy JWT
    const accessToken = sessionData.session?.access_token

    if (!accessToken) {
        throw new Error('User chưa đăng nhập')
    }

    // 3. Gửi request đến ASP.NET
    const response = await fetch(`${API_BASE_URL}${endpoint}`, {
        ...options,
        headers: {
            ...options.headers,
            Authorization: `Bearer ${accessToken}`,
            'Content-Type': 'application/json',
        },
    })

    // 4. Xử lý response
    if (!response.ok) {
        throw new Error(`API Error: ${response.status} ${response.statusText}`)
    }

    return response.json()
}