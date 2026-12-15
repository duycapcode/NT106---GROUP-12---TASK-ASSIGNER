import { getClient } from '@/features/auth/services/supabaseAuthService'

const API_BASE_URL = 'http://localhost:7000/api'

export class ApiError extends Error {
    readonly status: number

    constructor(status: number, message: string) {
        super(message)
        this.name = 'ApiError'
        this.status = status
    }
}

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
        // 4. Xử lý response
    if (!response.ok) {
        const raw = (await response.text()).trim()
        let detail = raw
        if (raw.startsWith('{') || raw.startsWith('"')) {
            try {
                const parsed = JSON.parse(raw)
                detail = typeof parsed === 'string'
                    ? parsed
                    : (parsed?.detail ?? parsed?.title ?? parsed?.message ?? raw)
            } catch {
                // Giữ nguyên raw nếu không parse được JSON
            }
        }
        throw new ApiError(response.status, detail || `API Error: ${response.status} ${response.statusText}`)
    }

    if (response.status === 204) {
        return null
    }

    return response.json()
}