<script setup lang="ts">
import { computed, onBeforeUnmount, ref, useId, watch } from 'vue'
import { useRoute, useRouter, type RouteLocationRaw } from 'vue-router'
import { useAuth } from '@/features/auth/composables/useAuth'
import { searchWorkspace, type WorkspaceSearchResult } from '@/services/SearchService'
import { withoutCodes } from '../tasks/taskNames'
import AppIcon, { type IconName } from '@/shared/components/AppIcon.vue'
import { normalizeText as normalize } from '@/shared/utils/text'
import { useCalendar } from '../calendar/useCalendar'
import { useClickOutside } from '../composables/useClickOutside'
import { onDeviceNotifyClick } from '../composables/deviceNotify'
import { useProfile } from '../composables/useProfile'
import { useWorkspace } from '../composables/useWorkspace'
import type { AppNotification, NotificationKind } from '../types'
import { timeAgo } from '../utils/format'
import UserAvatar from './UserAvatar.vue'

defineEmits<{ 'toggle-menu': [] }>()

const route = useRoute()
const router = useRouter()
const { logout } = useAuth()
const { profile, initials, isGuest } = useProfile()
const { events } = useCalendar()
const {
  tasks,
  projects,
  projectName,
  notifications,
  notificationsLoading,
  unreadCount,
  refreshNotifications,
  markNotificationRead,
  markAllNotificationsRead,
  removeNotification,
} = useWorkspace()

const isHome = computed(() => route.name === 'overview')

/* ----- Tìm kiếm ----- */
const query = ref('')
const searchOpen = ref(false)
const searchBox = ref<HTMLElement | null>(null)
const searchListId = useId()
useClickOutside(searchBox, () => (searchOpen.value = false))

const remoteResults = ref<WorkspaceSearchResult | null>(null)
const searchLoading = ref(false)
let searchTimer: ReturnType<typeof setTimeout> | null = null
let searchAbort: AbortController | null = null

watch(
  [query, isGuest],
  ([raw, guest]) => {
    if (searchTimer) {
      clearTimeout(searchTimer)
      searchTimer = null
    }
    searchAbort?.abort()
    searchAbort = null

    const q = raw.trim()
    if (!q || guest) {
      remoteResults.value = null
      searchLoading.value = false
      return
    }

    searchLoading.value = true
    const ctrl = new AbortController()
    searchAbort = ctrl
    searchTimer = setTimeout(() => {
      void searchWorkspace(q, 5, ctrl.signal)
        .then((res) => {
          if (ctrl.signal.aborted) return
          remoteResults.value = res
        })
        .catch(() => {
          if (ctrl.signal.aborted) return
          remoteResults.value = null
        })
        .finally(() => {
          if (!ctrl.signal.aborted) searchLoading.value = false
        })
    }, 220)
  },
)

onBeforeUnmount(() => {
  if (searchTimer) clearTimeout(searchTimer)
  searchAbort?.abort()
})

interface SearchItem {
  id: string
  title: string
  meta: string
  to: RouteLocationRaw
}

interface SearchGroup {
  key: string
  label: string
  items: SearchItem[]
}

const searchGroups = computed<SearchGroup[]>(() => {
  const raw = query.value.trim()
  if (!raw) return []

  if (isGuest.value) {
    const q = normalize(raw)
    const compact = q.replace(/\s+/g, '')
    const groups: SearchGroup[] = []

    const projectHits: SearchItem[] = projects
      .filter((p) => normalize(p.name).includes(q))
      .slice(0, 5)
      .map((p) => ({
        id: `p-${p.id}`,
        title: p.name,
        meta: 'Nhóm',
        to: { name: 'tasks', query: { scope: p.id } },
      }))
    if (projectHits.length) groups.push({ key: 'projects', label: 'Nhóm', items: projectHits })

    const taskHits: SearchItem[] = tasks.value
      .filter((t) => normalize(t.title).includes(q) || `tf-${t.key}`.includes(compact))
      .slice(0, 5)
      .map((t) => ({
        id: `t-${t.id}`,
        title: t.title,
        meta: projectName(t.projectId),
        to: { name: 'tasks', query: { task: `TF-${t.key}` } },
      }))
    if (taskHits.length) groups.push({ key: 'tasks', label: 'Công việc', items: taskHits })

    const eventHits: SearchItem[] = events.value
      .filter((e) => normalize(e.title).includes(q) || normalize(e.location).includes(q))
      .slice(0, 5)
      .map((e) => ({
        id: `ev-${e.id}`,
        title: e.title,
        meta: e.location ? `${e.date} · ${e.location}` : e.date,
        to: { name: 'calendar', query: { date: e.date } },
      }))
    if (eventHits.length) groups.push({ key: 'events', label: 'Sự kiện', items: eventHits })

    return groups
  }

  const r = remoteResults.value
  if (!r) return []
  const groups: SearchGroup[] = []

  if (r.projects.length) {
    groups.push({
      key: 'projects',
      label: 'Nhóm',
      items: r.projects.map((p) => ({
        id: `p-${p.projectId}`,
        title: p.name,
        meta: 'Nhóm',
        to: { name: 'team-channel', params: { groupId: String(p.projectId) } },
      })),
    })
  }
  if (r.tasks.length) {
    groups.push({
      key: 'tasks',
      label: 'Công việc',
      items: r.tasks.map((t) => ({
        id: `t-${t.taskId}`,
        title: t.title,
        meta: t.projectName,
        to: { name: 'tasks', query: { task: `TF-${t.taskId}` } },
      })),
    })
  }
  if (r.members.length) {
    groups.push({
      key: 'members',
      label: 'Thành viên',
      items: r.members.map((m) => ({
        id: `m-${m.userId}`,
        title: m.nickname || m.username,
        meta: [m.jobTitle, m.projectName].filter(Boolean).join(' · ') || 'Thành viên',
        to: { name: 'team-channel', params: { groupId: String(m.projectId) } },
      })),
    })
  }
  if (r.messages.length) {
    groups.push({
      key: 'messages',
      label: 'Tin nhắn',
      items: r.messages.map((m) => ({
        id: `msg-${m.messageId}`,
        title: m.snippet || '(Tệp đính kèm)',
        meta: `${m.authorName} · #${m.channelName} · ${m.projectName}`,
        to: { name: 'team-channel', params: { groupId: String(m.projectId), channelId: String(m.channelId) } },
      })),
    })
  }
  if (r.events.length) {
    groups.push({
      key: 'events',
      label: 'Sự kiện',
      items: r.events.map((e) => ({
        id: `ev-${e.eventId}`,
        title: e.title,
        meta: e.location ? `${e.date} · ${e.location}` : e.date,
        to: { name: 'calendar', query: { date: e.date } },
      })),
    })
  }

  return groups
})

function openResult(): void {
  searchOpen.value = false
  query.value = ''
  remoteResults.value = null
}

/* ----- Thông báo & menu tài khoản ----- */
const notifOpen = ref(false)
const notifBox = ref<HTMLElement | null>(null)
useClickOutside(notifBox, () => (notifOpen.value = false))

const unreadBadge = computed(() => (unreadCount.value > 99 ? '99+' : String(unreadCount.value)))

function toggleNotif(): void {
  notifOpen.value = !notifOpen.value
  if (notifOpen.value) void refreshNotifications(false)
}

const NOTIF_ICONS: Record<NotificationKind, IconName> = {
  mention: 'at',
  due_reminder: 'clock',
  calendar: 'calendar',
  comment: 'message',
  task: 'check-square',
}

const titleOf = (key: number) => tasks.value.find((t) => t.key === key)?.title
/** Thông báo cũ trong DB còn ghi mã TF-… */
const plainTitle = (text: string) => withoutCodes(text, titleOf)

function notifIcon(kind?: NotificationKind): IconName {
  return kind ? NOTIF_ICONS[kind] : 'check-square'
}

function openNotification(n: AppNotification): void {
  markNotificationRead(n.id)
  notifOpen.value = false
  if (n.taskId) {
    void router.push({ name: 'tasks', query: { task: `TF-${n.taskId}` } })
  } else if (n.projectId && n.channelId) {
    void router.push({ name: 'team-channel', params: { groupId: n.projectId, channelId: n.channelId } })
  } else if (n.eventDate) {
    void router.push({ name: 'calendar', query: { date: n.eventDate } })
  } else if (n.eventId) {
    void router.push({ name: 'calendar' })
  } else if (n.projectId) {
    void router.push({ name: 'team-channel', params: { groupId: n.projectId } })
  }
}

// Bấm vào thông báo của Windows / trình duyệt
onDeviceNotifyClick((n) => {
  if (n) openNotification(n)
  else notifOpen.value = true
})
onBeforeUnmount(() => onDeviceNotifyClick(null))

const userOpen = ref(false)
const userBox = ref<HTMLElement | null>(null)
useClickOutside(userBox, () => (userOpen.value = false))

async function onLogout(): Promise<void> {
  userOpen.value = false
  await logout()
  await router.replace({ name: 'login' })
}
</script>

<template>
  <header class="topbar">
    <button type="button" class="ws-icon-btn topbar__menu" aria-label="Mở menu" @click="$emit('toggle-menu')">
      <AppIcon name="menu" :size="20" />
    </button>

    <nav class="topbar__crumbs" aria-label="Vị trí">
      <ol>
        <li>
          <RouterLink v-if="!isHome" :to="{ name: 'overview' }">Trang chủ</RouterLink>
          <span v-else>Trang chủ</span>
        </li>
        <li aria-current="page">{{ route.meta.title }}</li>
      </ol>
    </nav>

    <div ref="searchBox" class="topbar__search">
      <AppIcon name="search" :size="18" class="topbar__search-icon" />
      <input
        v-model="query"
        type="search"
        class="topbar__search-input"
        placeholder="Tìm việc, nhóm, thành viên, tin nhắn…"
        aria-label="Tìm kiếm"
        role="combobox"
        :aria-expanded="searchOpen && !!query.trim()"
        :aria-controls="searchListId"
        @focus="searchOpen = true"
        @input="searchOpen = true"
        @keydown.escape="searchOpen = false"
      />
      <div v-if="searchOpen && query.trim()" :id="searchListId" class="dropdown topbar__results" role="listbox">
        <p v-if="searchLoading && !searchGroups.length" class="dropdown__empty">Đang tìm…</p>
        <p v-else-if="!searchGroups.length" class="dropdown__empty">Không tìm thấy kết quả cho “{{ query }}”.</p>
        <template v-else>
          <div v-for="group in searchGroups" :key="group.key" class="search-group">
            <p class="search-group__label">{{ group.label }}</p>
            <RouterLink
              v-for="item in group.items"
              :key="item.id"
              :to="item.to"
              class="dropdown__item dropdown__item--link"
              role="option"
              aria-selected="false"
              data-test="search-result"
              @click="openResult"
            >
              <strong>{{ item.title }}</strong>
              <span>{{ item.meta }}</span>
            </RouterLink>
          </div>
        </template>
      </div>
    </div>

    <div class="topbar__actions">
      <div ref="notifBox" class="topbar__anchor">
        <button
          type="button"
          class="ws-icon-btn"
          :aria-label="`Thông báo${unreadCount ? `, ${unreadCount} chưa đọc` : ''}`"
          :aria-expanded="notifOpen"
          @click="toggleNotif"
        >
          <AppIcon name="bell" :size="19" />
          <span v-if="unreadCount" class="topbar__badge" data-test="notif-badge">{{ unreadBadge }}</span>
        </button>
        <div v-if="notifOpen" class="dropdown topbar__panel">
          <div class="dropdown__head">
            <strong>Thông báo</strong>
            <button v-if="unreadCount" type="button" class="dropdown__link" @click="markAllNotificationsRead">
              Đánh dấu đã đọc
            </button>
          </div>
          <p v-if="notificationsLoading && !notifications.length" class="dropdown__empty">Đang tải thông báo…</p>
          <p v-else-if="!notifications.length" class="dropdown__empty">Chưa có thông báo nào.</p>
          <div v-else class="notif-list">
            <div
              v-for="n in notifications"
              :key="n.id"
              class="dropdown__item notif-item"
              :class="{ 'is-unread': !n.read }"
              role="button"
              tabindex="0"
              @click="openNotification(n)"
              @keydown.enter="openNotification(n)"
            >
              <span class="notif-item__icon" aria-hidden="true">
                <AppIcon :name="notifIcon(n.kind)" :size="16" />
              </span>
              <div class="notif-item__body">
                <strong>{{ plainTitle(n.title) }}</strong>
                <span v-if="n.body">{{ n.body }}</span>
                <small>{{ timeAgo(n.at) }}</small>
              </div>
              <button
                type="button"
                class="notif-item__del"
                aria-label="Xóa thông báo"
                title="Xóa thông báo"
                @click.stop="removeNotification(n.id)"
              >
                <AppIcon name="x" :size="14" />
              </button>
            </div>
          </div>
        </div>
      </div>

      <RouterLink :to="{ name: 'settings' }" class="ws-icon-btn" aria-label="Cài đặt">
        <AppIcon name="settings" :size="19" />
      </RouterLink>

      <div ref="userBox" class="topbar__anchor">
        <button
          type="button"
          class="topbar__user"
          :aria-expanded="userOpen"
          aria-haspopup="menu"
          @click="userOpen = !userOpen"
        >
          <UserAvatar :initials="initials" :src="profile.avatar" size="2.5rem" />
          <span class="topbar__user-text">
            <strong>{{ profile.displayName }}</strong>
          </span>
          <AppIcon name="chevron-down" :size="16" class="topbar__chevron" />
        </button>
        <div v-if="userOpen" class="dropdown topbar__panel topbar__panel--menu" role="menu">
          <RouterLink :to="{ name: 'profile' }" class="dropdown__action" role="menuitem" @click="userOpen = false">
            <AppIcon name="user" :size="18" /> Hồ sơ cá nhân
          </RouterLink>
          <RouterLink :to="{ name: 'settings' }" class="dropdown__action" role="menuitem" @click="userOpen = false">
            <AppIcon name="settings" :size="18" /> Cài đặt
          </RouterLink>
          <button type="button" class="dropdown__action is-danger" role="menuitem" @click="onLogout">
            <AppIcon name="log-out" :size="18" /> Đăng xuất
          </button>
        </div>
      </div>
    </div>
  </header>
</template>

<style scoped>
.topbar {
  display: flex;
  align-items: center;
  gap: 1.25rem;
  height: var(--topbar-h);
  padding: 0 clamp(1rem, 2.5vw, 2.5rem);
  border-bottom: 1px solid var(--ws-border);
  background: var(--ws-sidebar);
}

.topbar__menu {
  display: none;
}

.topbar__crumbs ol {
  display: flex;
  align-items: center;
  gap: 0.5rem;
  margin: 0;
  padding: 0;
  list-style: none;
  font-size: 0.875rem;
  white-space: nowrap;
}

.topbar__crumbs li:first-child {
  color: var(--ws-text-3);
}

.topbar__crumbs li:first-child a {
  color: inherit;
  text-decoration: none;
}

.topbar__crumbs li:first-child a:hover {
  color: var(--ws-text);
}

.topbar__crumbs li + li::before {
  content: '/';
  margin-right: 0.5rem;
  color: var(--ws-text-3);
}

.topbar__crumbs li[aria-current] {
  font-weight: 600;
}

.topbar__search {
  position: relative;
  flex: 1;
  max-width: 30rem;
  margin: 0 auto;
}

.topbar__search-icon {
  position: absolute;
  top: 50%;
  left: 0.875rem;
  color: var(--ws-text-3);
  transform: translateY(-50%);
  pointer-events: none;
}

.topbar__search-input {
  width: 100%;
  height: 2.75rem;
  padding: 0 1rem 0 2.625rem;
  border: 1px solid var(--ws-border);
  border-radius: var(--ws-radius-sm);
  background: var(--ws-surface);
  color: var(--ws-text);
  font-size: 0.875rem;
  outline: none;
  text-overflow: ellipsis;
}

.topbar__search-input::placeholder {
  color: var(--ws-text-3);
}

.topbar__search-input:focus {
  border-color: var(--ws-accent);
}

.topbar__actions {
  display: flex;
  align-items: center;
  gap: 0.625rem;
}

.topbar__anchor {
  position: relative;
}

.topbar__actions .ws-icon-btn {
  position: relative;
}

.topbar__badge {
  position: absolute;
  top: 0.25rem;
  right: 0.2rem;
  min-width: 1.0625rem;
  height: 1.0625rem;
  padding: 0 0.25rem;
  border-radius: 999px;
  background: var(--ws-danger-fill);
  color: #fff;
  font-size: 0.65rem;
  font-weight: 700;
  line-height: 1.0625rem;
  text-align: center;
}

.topbar__user {
  display: flex;
  align-items: center;
  gap: 0.75rem;
  margin-left: 0.5rem;
  padding: 0.25rem 0.5rem 0.25rem 0.25rem;
  border: 0;
  border-radius: 999px;
  background: transparent;
  color: inherit;
  cursor: pointer;
  text-align: left;
}

.topbar__user:hover {
  background: var(--ws-surface);
}

.topbar__user-text {
  display: flex;
  flex-direction: column;
  max-width: 10rem;
}

.topbar__user-text strong {
  overflow: hidden;
  font-size: 0.875rem;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.topbar__user-text span {
  color: var(--ws-text-3);
  font-size: 0.75rem;
}

.topbar__chevron {
  color: var(--ws-text-3);
}

/* ----- Dropdown ----- */
.dropdown {
  position: absolute;
  top: calc(100% + 0.5rem);
  z-index: 30;
  display: flex;
  flex-direction: column;
  padding: 0.375rem;
  border: 1px solid var(--ws-border-strong);
  border-radius: 0.875rem;
  background: var(--ws-surface);
  box-shadow: var(--ws-shadow);
}

.topbar__results {
  right: 0;
  left: 0;
  max-height: 26rem;
  overflow-y: auto;
}

.search-group + .search-group {
  margin-top: 0.25rem;
  padding-top: 0.25rem;
  border-top: 1px solid var(--ws-border);
}

.search-group__label {
  margin: 0;
  padding: 0.375rem 0.625rem 0.25rem;
  color: var(--ws-text-3);
  font-size: 0.6875rem;
  font-weight: 700;
  letter-spacing: 0.06em;
  text-transform: uppercase;
}

.topbar__panel {
  right: 0;
  width: 22.5rem;
}

.notif-list {
  display: flex;
  flex-direction: column;
  gap: 0.125rem;
  max-height: 26rem;
  overflow-y: auto;
}

.dropdown__item.notif-item {
  display: grid;
  grid-template-columns: auto minmax(0, 1fr) auto;
  align-items: start;
  gap: 0.625rem;
  flex: none;
  cursor: pointer;
}

.notif-item:hover {
  background: var(--ws-surface-2);
}

.notif-item__icon {
  display: grid;
  place-items: center;
  width: 1.875rem;
  height: 1.875rem;
  border-radius: 0.5rem;
  background: var(--ws-surface-2);
  color: var(--ws-accent-text);
  flex: none;
}

.notif-item.is-unread .notif-item__icon {
  background: var(--ws-accent);
  color: var(--ws-on-accent, #fff);
}

.notif-item__body {
  display: flex;
  flex-direction: column;
  gap: 0.125rem;
  min-width: 0;
}

.notif-item__body strong,
.notif-item__body span {
  overflow: hidden;
  text-overflow: ellipsis;
}

.notif-item__del {
  display: grid;
  place-items: center;
  width: 1.375rem;
  height: 1.375rem;
  padding: 0;
  border: 0;
  border-radius: 0.375rem;
  background: transparent;
  color: var(--ws-text-3);
  cursor: pointer;
  opacity: 0;
  transition: opacity 0.15s ease, background-color 0.15s ease, color 0.15s ease;
}

.notif-item:hover .notif-item__del,
.notif-item:focus-within .notif-item__del {
  opacity: 1;
}

.notif-item__del:hover {
  background: var(--ws-surface-3);
  color: var(--ws-text);
}

.topbar__panel--menu {
  width: 13.5rem;
}

.dropdown__head {
  display: flex;
  align-items: center;
  justify-content: space-between;
  padding: 0.5rem 0.625rem;
}

.dropdown__link {
  padding: 0;
  border: 0;
  background: none;
  color: var(--ws-accent-text);
  font-size: 0.8125rem;
  font-weight: 600;
  cursor: pointer;
}

.dropdown__empty {
  margin: 0;
  padding: 0.75rem;
  color: var(--ws-text-2);
  font-size: 0.875rem;
}

.dropdown__item {
  display: flex;
  flex-direction: column;
  gap: 0.125rem;
  padding: 0.625rem;
  border-radius: 0.625rem;
  font-size: 0.875rem;
}

.dropdown__item span {
  color: var(--ws-text-2);
  font-size: 0.8125rem;
}

.dropdown__item small {
  color: var(--ws-text-3);
  font-size: 0.75rem;
}

.dropdown__item--link {
  color: var(--ws-text);
  text-decoration: none;
}

.dropdown__item--link:hover,
.dropdown__item--link:focus-visible {
  background: var(--ws-surface-2);
}

.dropdown__item.is-unread {
  background: var(--ws-accent-soft);
}

.dropdown__item + .dropdown__item {
  margin-top: 0.125rem;
}

.dropdown__action {
  display: flex;
  align-items: center;
  gap: 0.625rem;
  width: 100%;
  padding: 0.625rem;
  border: 0;
  border-radius: 0.625rem;
  background: none;
  color: var(--ws-text);
  font-size: 0.875rem;
  text-align: left;
  text-decoration: none;
  cursor: pointer;
}

.dropdown__action:hover {
  background: var(--ws-surface-2);
}

.dropdown__action.is-danger {
  color: var(--ws-danger);
}

@media (max-width: 64rem) {
  .topbar__menu {
    display: inline-grid;
  }
}

@media (max-width: 52rem) {
  .topbar__crumbs,
  .topbar__user-text,
  .topbar__chevron {
    display: none;
  }

  .topbar__search {
    margin: 0;
  }
}

/* Neo bảng thả xuống vào cả thanh trên cùng: neo vào chuông thì mép trái tràn khỏi màn hình */
@media (max-width: 40rem) {
  .topbar {
    position: relative;
  }

  .topbar__anchor {
    position: static;
  }

  .topbar__panel {
    right: 1rem;
  }

  .topbar__panel:not(.topbar__panel--menu) {
    width: min(22.5rem, calc(100vw - 2rem));
  }
}

@media (max-width: 30rem) {
  .topbar {
    gap: 0.5rem;
  }

  .topbar__actions > .ws-icon-btn {
    display: none;
  }
}
</style>
