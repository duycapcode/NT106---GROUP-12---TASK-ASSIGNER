import { readonly, ref, watch } from 'vue'
import { useAuth } from '@/features/auth/composables/useAuth'
import { chatRealtime } from '@/services/ChatRealtimeService'
import { updateMyPreferences } from '@/services/UserService'
import { ACCENTS, DEFAULT_ACCENT } from '../data/constants'
import type { Preferences } from '../types'
import { loadJSON, saveJSON } from './storage'

const prefsKey = (id: string) => `taskflow:preferences:${id}`

const DEFAULTS: Preferences = {
  theme: 'dark',
  accent: DEFAULT_ACCENT,
  notifications: { taskReminders: true, mentions: true },
}

function normalizePreferences(source?: Partial<Preferences> | null): Preferences {
  const theme = source?.theme === 'light' || source?.theme === 'dark' ? source.theme : DEFAULTS.theme
  const accent =
    typeof source?.accent === 'string' && ACCENTS.some((a) => a.value === source.accent)
      ? source.accent
      : DEFAULTS.accent
  return {
    theme,
    accent,
    notifications: {
      taskReminders: source?.notifications?.taskReminders ?? DEFAULTS.notifications.taskReminders,
      mentions: source?.notifications?.mentions ?? DEFAULTS.notifications.mentions,
    },
  }
}

/** Bản sao thuần (không phải proxy reactive) để làm bản nháp hoặc lưu. */
export function clonePreferences(source: Preferences): Preferences {
  return { ...source, notifications: { ...source.notifications } }
}

const prefs = ref<Preferences>(clonePreferences(DEFAULTS))
let bound = false

function ensureBound(): void {
  if (bound) return
  bound = true
  const { user, isGuest } = useAuth()

  watch(
    () => user.value?.id ?? null,
    (id) => {
      if (!id) {
        prefs.value = clonePreferences(DEFAULTS)
        return
      }
      prefs.value = normalizePreferences(loadJSON<Partial<Preferences>>(prefsKey(id), {}))
    },
    { immediate: true, flush: 'sync' },
  )

  chatRealtime.on((ev) => {
    if (ev.type !== 'UserPreferencesUpdated') return
    const id = user.value?.id
    if (!id || isGuest.value) return
    const next = normalizePreferences({
      theme: ev.theme,
      accent: ev.accent,
      notifications: ev.notifications,
    })
    prefs.value = next
    saveJSON(prefsKey(id), next)
  })
}

export function usePreferences() {
  ensureBound()
  const { user, isGuest } = useAuth()

  function applyLocal(next: Partial<Preferences>): Preferences {
    const normalized = normalizePreferences(next)
    prefs.value = normalized
    const id = user.value?.id
    if (id) saveJSON(prefsKey(id), normalized)
    return normalized
  }

  function applyFromServer(next: Partial<Preferences>): void {
    applyLocal(next)
  }

  /** Lưu cài đặt đã chỉnh (form Cài đặt giữ bản nháp, chỉ áp dụng khi bấm Lưu). */
  async function save(next: Preferences): Promise<void> {
    const normalized = normalizePreferences(next)
    const id = user.value?.id
    if (id && !isGuest.value) {
      const saved = await updateMyPreferences(normalized)
      if (user.value?.id !== id) {
        throw new Error('Tài khoản đã thay đổi. Hãy thử lại.')
      }
      applyLocal(saved.preferences ?? normalized)
      return
    }
    applyLocal(normalized)
  }

  return { prefs: readonly(prefs), save, applyFromServer }
}
