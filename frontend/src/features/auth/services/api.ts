import { getClient } from '@/features/auth/services/supabaseAuthService'

/** Máy chủ chung của nhóm (Azure). */
const DEFAULT_API_ORIGIN = 'https://taskflowapp-aabbhmgcc2d2fqfa.malaysiawest-01.azurewebsites.net'

// Ghi đè bằng VITE_API_ORIGIN (frontend/.env.local, không đưa lên git), ví dụ http://localhost:7000 để dùng
// backend chạy AI trên máy. "same-origin": gọi về đúng máy đã mở trang (backend tự phục vụ frontend, app desktop).
const override = import.meta.env.VITE_API_ORIGIN?.trim()
export const API_ORIGIN: string =
    override === 'same-origin' && typeof window !== 'undefined' ? window.location.origin
    : override && override !== 'same-origin' ? override.replace(/\/+$/, '')
    : DEFAULT_API_ORIGIN
const API_BASE_URL = `${API_ORIGIN}/api`

export class ApiError extends Error {
    readonly status: number

    constructor(status: number, message: string) {
        super(message)
        this.name = 'ApiError'
        this.status = status
    }
}

export async function getAccessToken(): Promise<string> {
    const { data: sessionData, error } = await getClient().auth.getSession()
    if (error) throw error
    const accessToken = sessionData.session?.access_token
    if (!accessToken) throw new Error('User chưa đăng nhập')
    return accessToken
}

/** Trang lỗi của máy chủ (stack trace, HTML) dài nhiều dòng và có thể chứa token: không đưa ra giao diện hay console. */
function readableDetail(status: number, detail: string): string {
    if (detail.length <= 300 && !detail.includes('\n') && !detail.startsWith('<')) return detail
    return status >= 500
        ? `Máy chủ đang gặp lỗi (${status}). Hãy thử lại sau ít phút.`
        : `Yêu cầu không thực hiện được (${status}).`
}

async function throwIfError(response: Response): Promise<void> {
    if (response.ok) return
    const raw = (await response.text()).trim()
    let detail = readableDetail(response.status, raw)
    if (raw.startsWith('{') || raw.startsWith('"')) {
        try {
            const parsed = JSON.parse(raw)
            detail = typeof parsed === 'string'
                ? parsed
                : (parsed?.detail ?? parsed?.title ?? parsed?.message ?? detail)
        } catch {
            // Không phải JSON: giữ detail ở trên
        }
    }
    throw new ApiError(response.status, detail || `API Error: ${response.status} ${response.statusText}`)
}

export async function apiFetch(endpoint: string, options: RequestInit = {}) {
    const accessToken = await getAccessToken()
    const response = await fetch(`${API_BASE_URL}${endpoint}`, {
        ...options,
        headers: {
            ...options.headers,
            Authorization: `Bearer ${accessToken}`,
            'Content-Type': 'application/json',
        },
    })

    await throwIfError(response)
    if (response.status === 204) return null
    return response.json()
}

export async function apiFetchForm(endpoint: string, body: FormData, options: RequestInit = {}) {
    const accessToken = await getAccessToken()
    const response = await fetch(`${API_BASE_URL}${endpoint}`, {
        ...options,
        method: options.method ?? 'POST',
        body,
        headers: {
            ...options.headers,
            Authorization: `Bearer ${accessToken}`,
        },
    })

    await throwIfError(response)
    if (response.status === 204) return null
    return response.json()
}

export async function apiFetchBlob(endpoint: string, signal?: AbortSignal): Promise<Blob> {
    const accessToken = await getAccessToken()
    const response = await fetch(`${API_BASE_URL}${endpoint}`, {
        signal,
        headers: {
            Authorization: `Bearer ${accessToken}`,
        },
    })

    await throwIfError(response)
    return response.blob()
}
