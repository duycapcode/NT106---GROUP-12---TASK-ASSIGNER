import { getClient } from '@/features/auth/services/supabaseAuthService'

export const API_ORIGIN = 'https://taskflowapp-aabbhmgcc2d2fqfa.malaysiawest-01.azurewebsites.net'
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

async function throwIfError(response: Response): Promise<void> {
    if (response.ok) return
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
