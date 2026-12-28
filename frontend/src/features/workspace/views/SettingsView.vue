<script setup lang="ts">
import { computed, reactive, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useAuth } from '@/features/auth/composables/useAuth'
import { AuthError } from '@/features/auth/services/AuthError'
import { getErrorMessage } from '@/features/auth/utils/errors'
import { strongPassword } from '@/features/auth/utils/validators'
import AppIcon, { type IconName } from '@/shared/components/AppIcon.vue'
import BaseButton from '@/shared/components/BaseButton.vue'
import PanelCard from '../components/PanelCard.vue'
import ToggleSwitch from '../components/ToggleSwitch.vue'
import { ACCENTS } from '../data/constants'
import { deviceNotifyOn, deviceNotifySupported, setDeviceNotify, testDeviceNotify } from '../composables/deviceNotify'
import { clonePreferences, usePreferences } from '../composables/usePreferences'
import { useProfile } from '../composables/useProfile'
import type { NotificationPrefs, Preferences, ThemeMode } from '../types'

type TabKey = 'account' | 'appearance' | 'notifications' | 'security' | 'integrations'

const TABS: { key: TabKey; label: string; icon: IconName; title: string; subtitle: string }[] = [
  { key: 'account', label: 'Tài khoản', icon: 'user', title: 'Tài khoản', subtitle: 'Thông tin đăng nhập và phiên làm việc.' },
  { key: 'appearance', label: 'Giao diện', icon: 'palette', title: 'Giao diện và trải nghiệm', subtitle: 'Đồng bộ thiết kế trên toàn bộ không gian làm việc.' },
  { key: 'notifications', label: 'Thông báo', icon: 'bell', title: 'Thông báo', subtitle: 'Chọn những gì TaskFlow nên nhắc bạn.' },
  { key: 'security', label: 'Bảo mật', icon: 'lock', title: 'Bảo mật', subtitle: 'Mật khẩu và quyền truy cập tài khoản.' },
  { key: 'integrations', label: 'Kết nối', icon: 'link', title: 'Kết nối', subtitle: 'Liên kết TaskFlow với các công cụ bạn đang dùng.' },
]

const THEMES: { value: ThemeMode; label: string; hint: string }[] = [
  { value: 'dark', label: 'Tối', hint: 'Tối ưu cho môi trường ít ánh sáng' },
  { value: 'light', label: 'Sáng', hint: 'Giao diện sáng, tương phản rõ' },
]

const NOTIFICATION_OPTIONS: { key: keyof NotificationPrefs; label: string; hint: string }[] = [
  { key: 'taskReminders', label: 'Nhắc việc sắp đến hạn', hint: 'Nhắc trước hạn chót và lịch họp quan trọng.' },
  { key: 'mentions', label: 'Khi được nhắc tên', hint: 'Báo khi có người nhắc đến bạn trong bình luận.' },
]

const INTEGRATIONS = [
  { name: 'Google Calendar', hint: 'Đồng bộ hạn công việc vào lịch.' },
  { name: 'Slack', hint: 'Nhận thông báo trong kênh nhóm.' },
  { name: 'GitHub', hint: 'Gắn pull request vào công việc.' },
]

const route = useRoute()
const router = useRouter()
const { changePassword, logout } = useAuth()
const { user, isGuest, profile } = useProfile()
const { prefs, save } = usePreferences()

const activeTab = computed<TabKey>(() => {
  const tab = route.query.tab
  return TABS.some((t) => t.key === tab) ? (tab as TabKey) : 'appearance'
})
const current = computed(() => TABS.find((t) => t.key === activeTab.value)!)

/* Bản nháp: chỉ áp dụng khi bấm "Lưu thay đổi" */
const draft = ref<Preferences>(clonePreferences(prefs.value))
const saved = ref(false)
const saving = ref(false)
const saveError = ref('')

const dirty = computed(() => JSON.stringify(draft.value) !== JSON.stringify(prefs.value))
watch(dirty, (isDirty) => {
  if (isDirty) {
    saved.value = false
    saveError.value = ''
  }
})
watch(
  prefs,
  (next) => {
    if (!dirty.value && !saving.value) {
      draft.value = clonePreferences(next)
    }
  },
  { deep: true },
)

const hasSaveBar = computed(() => activeTab.value === 'appearance' || activeTab.value === 'notifications')

async function onSave(): Promise<void> {
  if (saving.value) return
  saving.value = true
  saveError.value = ''
  try {
    await save(draft.value)
    saved.value = true
  } catch (err) {
    console.error('Lỗi lưu cài đặt:', err)
    saveError.value = getErrorMessage(err)
  } finally {
    saving.value = false
  }
}

function onReset(): void {
  saveError.value = ''
  draft.value = clonePreferences(prefs.value)
}

/* ----- Thông báo trên máy: lưu riêng ở máy này, áp dụng ngay ----- */
const deviceMsg = ref('')

async function onDeviceNotify(on: boolean): Promise<void> {
  const ok = await setDeviceNotify(on)
  deviceMsg.value = on && !ok ? 'Trình duyệt đang chặn thông báo. Hãy cho phép ở biểu tượng cạnh thanh địa chỉ.' : ''
}

async function onTestNotify(): Promise<void> {
  deviceMsg.value = (await testDeviceNotify())
    ? 'Đã gửi. Nếu không thấy, kiểm tra Cài đặt Windows > Hệ thống > Thông báo và chế độ Không làm phiền.'
    : 'Máy không nhận thông báo. Kiểm tra Cài đặt Windows > Hệ thống > Thông báo.'
}

/* ----- Đổi mật khẩu ----- */
const pwForm = reactive({
  currentPassword: '',
  newPassword: '',
  confirmPassword: '',
})
const pwErrors = reactive({
  currentPassword: '',
  newPassword: '',
  confirmPassword: '',
})
const pwGeneralError = ref('')
const pwSuccess = ref('')
const pwSubmitting = ref(false)

function clearPasswordErrors(): void {
  pwErrors.currentPassword = ''
  pwErrors.newPassword = ''
  pwErrors.confirmPassword = ''
  pwGeneralError.value = ''
}

async function onChangePassword(): Promise<void> {
  if (pwSubmitting.value || isGuest.value) return
  clearPasswordErrors()
  pwSuccess.value = ''

  if (!pwForm.currentPassword) {
    pwErrors.currentPassword = 'Nhập mật khẩu hiện tại.'
  }
  const newCheck = strongPassword('Mật khẩu mới cần ít nhất 8 kí tự, gồm cả chữ và số.')(pwForm.newPassword)
  if (newCheck !== true) {
    pwErrors.newPassword = newCheck
  } else if (pwForm.newPassword === pwForm.currentPassword) {
    pwErrors.newPassword = 'Mật khẩu mới không được trùng mật khẩu hiện tại.'
  }
  if (!pwForm.confirmPassword) {
    pwErrors.confirmPassword = 'Nhập lại mật khẩu mới.'
  } else if (pwForm.confirmPassword !== pwForm.newPassword) {
    pwErrors.confirmPassword = 'Mật khẩu xác nhận chưa khớp.'
  }

  if (pwErrors.currentPassword || pwErrors.newPassword || pwErrors.confirmPassword) return

  pwSubmitting.value = true
  try {
    await changePassword({
      currentPassword: pwForm.currentPassword,
      newPassword: pwForm.newPassword,
    })
    pwForm.currentPassword = ''
    pwForm.newPassword = ''
    pwForm.confirmPassword = ''
    pwSuccess.value = 'Đã cập nhật mật khẩu mới thành công.'
  } catch (err) {
    if (err instanceof AuthError && err.field && err.field in pwErrors) {
      pwErrors[err.field as keyof typeof pwErrors] = err.message
    } else if (err instanceof AuthError && err.field === 'password') {
      pwErrors.newPassword = err.message
    } else {
      pwGeneralError.value = getErrorMessage(err)
    }
  } finally {
    pwSubmitting.value = false
  }
}

async function onLogout(): Promise<void> {
  await logout()
  await router.replace({ name: 'login' })
}
</script>

<template>
  <div class="ws-page">
    <header>
      <h1 class="ws-title">Cài đặt</h1>
      <p class="ws-subtitle">Điều chỉnh cách TaskFlow hoạt động theo nhu cầu của bạn.</p>
    </header>

    <div class="settings">
      <nav class="settings__nav" aria-label="Danh mục cài đặt">
        <h2 class="settings__nav-title">Danh mục cài đặt</h2>
        <ul>
          <li v-for="tab in TABS" :key="tab.key">
            <RouterLink
              :to="{ query: { tab: tab.key } }"
              replace
              class="settings__tab"
              :class="{ 'is-active': tab.key === activeTab }"
              :aria-current="tab.key === activeTab ? 'page' : undefined"
            >
              <AppIcon :name="tab.icon" :size="20" :stroke-width="1.8" />
              {{ tab.label }}
            </RouterLink>
          </li>
        </ul>
      </nav>

      <PanelCard :title="current.title" :subtitle="current.subtitle" class="settings__panel">
        <!-- Tài khoản -->
        <div v-if="activeTab === 'account'" class="group">
          <dl class="kv">
            <div><dt>Họ và tên</dt><dd>{{ profile.displayName || user?.username }}</dd></div>
            <div><dt>Chức danh</dt><dd>{{ profile.jobTitle || 'Chưa cập nhật' }}</dd></div>
            <div><dt>Email</dt><dd>{{ user?.email || '—' }}</dd></div>
            <div><dt>Loại tài khoản</dt><dd>{{ isGuest ? 'Khách (dữ liệu không được lưu)' : 'Thành viên' }}</dd></div>
          </dl>
          <div class="row">
            <div>
              <h3 class="row__title">Hồ sơ cá nhân</h3>
              <p class="row__hint">Đổi họ và tên hiển thị, chức danh và ảnh đại diện.</p>
            </div>
            <RouterLink :to="{ name: 'profile' }" class="link-btn">Mở hồ sơ</RouterLink>
          </div>
          <div class="row">
            <div>
              <h3 class="row__title">Đăng xuất</h3>
              <p class="row__hint">Kết thúc phiên làm việc trên thiết bị này.</p>
            </div>
            <button type="button" class="link-btn link-btn--danger" @click="onLogout">
              <AppIcon name="log-out" :size="16" /> Đăng xuất
            </button>
          </div>
        </div>

        <!-- Giao diện -->
        <div v-else-if="activeTab === 'appearance'" class="group">
          <div class="section">
            <h3 id="theme-label" class="section__title">Chế độ hiển thị</h3>
            <div class="themes" role="radiogroup" aria-labelledby="theme-label">
              <label v-for="theme in THEMES" :key="theme.value" class="theme" :class="{ 'is-active': draft.theme === theme.value }">
                <input v-model="draft.theme" type="radio" name="theme" :value="theme.value" class="visually-hidden" />
                <span class="theme__preview" :class="`theme__preview--${theme.value}`" aria-hidden="true">
                  <i /><i /><i />
                </span>
                <span class="theme__text">
                  <span class="theme__radio" aria-hidden="true" />
                  <strong>{{ theme.label }}</strong>
                </span>
                <span class="theme__hint">{{ theme.hint }}</span>
              </label>
            </div>
          </div>

          <div class="section">
            <h3 id="accent-label" class="section__title">Màu chủ đạo</h3>
            <div class="accents" role="radiogroup" aria-labelledby="accent-label">
              <label v-for="accent in ACCENTS" :key="accent.value" class="accent" :title="accent.label">
                <input v-model="draft.accent" type="radio" name="accent" :value="accent.value" class="visually-hidden" />
                <span class="accent__dot" :style="{ background: accent.value, color: accent.on }">
                  <AppIcon v-if="draft.accent === accent.value" name="check" :size="18" :stroke-width="3" />
                </span>
                <span class="visually-hidden">{{ accent.label }}</span>
              </label>
            </div>
          </div>
        </div>

        <!-- Thông báo -->
        <div v-else-if="activeTab === 'notifications'" class="group">
          <div v-for="opt in NOTIFICATION_OPTIONS" :key="opt.key" class="row">
            <div>
              <h3 class="row__title">{{ opt.label }}</h3>
              <p class="row__hint">{{ opt.hint }}</p>
            </div>
            <ToggleSwitch v-model="draft.notifications[opt.key]" :label="opt.label" />
          </div>
          <div v-if="deviceNotifySupported" class="row">
            <div>
              <h3 class="row__title">Hiện thông báo công việc trên máy</h3>
              <p class="row__hint">Báo ở góc màn hình khi được giao việc, đổi trạng thái, có bình luận hoặc sắp đến hạn. Chỉ áp dụng cho máy này.</p>
              <p v-if="deviceMsg" class="row__hint" role="status">{{ deviceMsg }}</p>
            </div>
            <div class="row__side">
              <button v-if="deviceNotifyOn" type="button" class="row__link" data-test="device-notify-test" @click="onTestNotify">Gửi thử</button>
              <ToggleSwitch
                :model-value="deviceNotifyOn"
                label="Hiện thông báo công việc trên máy"
                @update:model-value="onDeviceNotify"
              />
            </div>
          </div>
        </div>

        <!-- Bảo mật -->
        <div v-else-if="activeTab === 'security'" class="group">
          <div class="section">
            <div class="sec-head">
              <div>
                <h3 class="row__title">Đổi mật khẩu</h3>
                <p class="row__hint">Nhập mật khẩu hiện tại để đặt mật khẩu mới ngay tại đây.</p>
              </div>
              <span v-if="isGuest" class="row__hint">Không khả dụng ở chế độ Khách</span>
            </div>

            <form v-if="!isGuest" class="pw-form" novalidate @submit.prevent="onChangePassword">
              <p v-if="pwGeneralError" class="pw-alert pw-alert--error" role="alert">{{ pwGeneralError }}</p>
              <p v-else-if="pwSuccess" class="pw-alert pw-alert--success" role="status">{{ pwSuccess }}</p>

              <div>
                <label class="ws-label" for="pw-current">Mật khẩu hiện tại</label>
                <input
                  id="pw-current"
                  v-model="pwForm.currentPassword"
                  type="password"
                  class="ws-input"
                  autocomplete="current-password"
                  :disabled="pwSubmitting"
                />
                <p v-if="pwErrors.currentPassword" class="pw-error">{{ pwErrors.currentPassword }}</p>
              </div>

              <div class="pw-grid">
                <div>
                  <label class="ws-label" for="pw-new">Mật khẩu mới</label>
                  <input
                    id="pw-new"
                    v-model="pwForm.newPassword"
                    type="password"
                    class="ws-input"
                    autocomplete="new-password"
                    :disabled="pwSubmitting"
                  />
                  <p v-if="pwErrors.newPassword" class="pw-error">{{ pwErrors.newPassword }}</p>
                </div>
                <div>
                  <label class="ws-label" for="pw-confirm">Xác nhận mật khẩu mới</label>
                  <input
                    id="pw-confirm"
                    v-model="pwForm.confirmPassword"
                    type="password"
                    class="ws-input"
                    autocomplete="new-password"
                    :disabled="pwSubmitting"
                  />
                  <p v-if="pwErrors.confirmPassword" class="pw-error">{{ pwErrors.confirmPassword }}</p>
                </div>
              </div>

              <div class="pw-actions">
                <BaseButton type="submit" class="ws-btn-auto" :loading="pwSubmitting">Cập nhật mật khẩu</BaseButton>
                <RouterLink :to="{ name: 'forgot-password' }" class="sec-forgot">
                  Quên mật khẩu? Gửi liên kết đặt lại qua email
                </RouterLink>
              </div>
            </form>
          </div>
          <div class="row">
            <div>
              <h3 class="row__title">Xác thực hai bước</h3>
              <p class="row__hint">Thêm một lớp bảo vệ khi đăng nhập.</p>
            </div>
            <span class="soon">Sắp có</span>
          </div>
        </div>

        <!-- Kết nối -->
        <div v-else class="group">
          <div v-for="app in INTEGRATIONS" :key="app.name" class="row">
            <div>
              <h3 class="row__title">{{ app.name }}</h3>
              <p class="row__hint">{{ app.hint }}</p>
            </div>
            <span class="soon">Sắp có</span>
          </div>
        </div>

        <footer v-if="hasSaveBar" class="savebar">
          <p class="savebar__status" :class="{ 'is-error': !!saveError }" :role="saveError ? 'alert' : 'status'">
            <template v-if="saveError">{{ saveError }}</template>
            <template v-else-if="dirty">Bạn có thay đổi chưa lưu.</template>
            <template v-else-if="saved">Đã lưu thay đổi.</template>
          </p>
          <BaseButton v-if="dirty" variant="secondary" class="ws-btn-auto" :disabled="saving" @click="onReset">Huỷ</BaseButton>
          <BaseButton class="ws-btn-auto" :loading="saving" :disabled="!dirty" @click="onSave">Lưu thay đổi</BaseButton>
        </footer>
      </PanelCard>
    </div>
  </div>
</template>

<style scoped>
.settings {
  display: grid;
  grid-template-columns: minmax(14rem, 18rem) minmax(0, 1fr);
  align-items: start;
  gap: var(--ws-gap);
}

/* ----- Danh mục ----- */
.settings__nav {
  padding: 1.25rem 0.875rem;
  border: 1px solid var(--ws-border);
  border-radius: var(--ws-radius);
  background: var(--ws-surface);
}

.settings__nav-title {
  margin: 0 0 0.75rem;
  padding: 0 0.75rem;
  font-size: 1.0625rem;
  font-weight: 700;
}

.settings__nav ul {
  display: flex;
  flex-direction: column;
  gap: 0.25rem;
  margin: 0;
  padding: 0;
  list-style: none;
}

.settings__tab {
  display: flex;
  align-items: center;
  gap: 0.875rem;
  height: 2.875rem;
  padding: 0 0.75rem;
  border-radius: var(--ws-radius-sm);
  color: var(--ws-text-2);
  font-size: 0.9375rem;
  font-weight: 500;
  text-decoration: none;
}

.settings__tab:hover {
  background: var(--ws-surface-2);
  color: var(--ws-text);
}

.settings__tab.is-active {
  background: var(--ws-accent-soft);
  color: var(--ws-text);
  font-weight: 600;
}

.settings__tab.is-active svg {
  color: var(--ws-accent-text);
}

.settings__panel {
  min-height: 26rem;
}

.group {
  display: flex;
  flex: 1;
  flex-direction: column;
  padding-top: 0.5rem;
}

/* ----- Khối trong panel ----- */
.section {
  padding-bottom: 1.5rem;
}

.section + .section {
  padding-top: 1.5rem;
  border-top: 1px solid var(--ws-border);
}

.section__title {
  margin: 0 0 1rem;
  font-size: 1rem;
  font-weight: 700;
}

.themes {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: 1rem;
}

.theme {
  display: flex;
  flex-direction: column;
  gap: 0.625rem;
  padding: 1rem;
  border: 1px solid var(--ws-border-strong);
  border-radius: 1rem;
  background: var(--ws-surface-2);
  cursor: pointer;
  transition:
    border-color 0.15s ease,
    background-color 0.15s ease;
}

.theme:hover {
  border-color: var(--ws-text-3);
}

.theme.is-active {
  border-color: var(--ws-accent);
  background: var(--ws-accent-soft);
}

.theme:has(input:focus-visible) {
  outline: 2px solid var(--ws-accent);
  outline-offset: 2px;
}

.theme__preview {
  display: grid;
  grid-template-columns: 1fr 3fr;
  grid-template-rows: 1fr 1fr;
  gap: 0.375rem;
  height: 4.5rem;
  padding: 0.5rem;
  border-radius: 0.625rem;
}

.theme__preview i {
  border-radius: 0.375rem;
}

.theme__preview i:first-child {
  grid-row: span 2;
}

.theme__preview--dark {
  background: #0f1729;
}

.theme__preview--dark i {
  background: #212e4c;
}

.theme__preview--light {
  background: #e7ebf4;
}

.theme__preview--light i {
  background: #ffffff;
}

.theme__text {
  display: flex;
  align-items: center;
  gap: 0.625rem;
}

.theme__radio {
  width: 1.125rem;
  height: 1.125rem;
  border: 2px solid var(--ws-text-3);
  border-radius: 50%;
}

.theme.is-active .theme__radio {
  border: 5px solid var(--ws-accent);
}

.theme__hint {
  color: var(--ws-text-2);
  font-size: 0.875rem;
}

.accents {
  display: flex;
  flex-wrap: wrap;
  gap: 0.875rem;
}

.accent {
  cursor: pointer;
}

.accent__dot {
  display: grid;
  place-items: center;
  width: 2.75rem;
  height: 2.75rem;
  border-radius: 50%;
  transition: transform 0.15s ease;
}

.accent:hover .accent__dot {
  transform: scale(1.08);
}

.accent:has(input:checked) .accent__dot {
  box-shadow:
    0 0 0 3px var(--ws-surface),
    0 0 0 5px var(--ws-text);
}

.accent:has(input:focus-visible) .accent__dot {
  outline: 2px solid var(--ws-accent);
  outline-offset: 6px;
}

/* ----- Hàng thiết lập ----- */
.row {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 1.5rem;
  padding: 1rem 0;
}

.row + .row,
.kv + .row {
  border-top: 1px solid var(--ws-border);
}

.row__title {
  margin: 0;
  font-size: 0.9375rem;
  font-weight: 600;
}

.row__side {
  display: flex;
  flex: none;
  align-items: center;
  gap: 1rem;
}

.row__link {
  padding: 0.25rem;
  border: 0;
  background: none;
  color: var(--ws-accent-text, var(--ws-accent));
  font: inherit;
  font-size: 0.875rem;
  font-weight: 600;
  cursor: pointer;
}

.row__link:hover {
  text-decoration: underline;
}

.row__hint {
  margin: 0.25rem 0 0;
  color: var(--ws-text-2);
  font-size: 0.875rem;
}

.kv {
  display: grid;
  gap: 0.875rem;
  margin: 0 0 1rem;
}

.kv div {
  display: grid;
  grid-template-columns: 9rem minmax(0, 1fr);
  gap: 1rem;
}

.kv dt {
  color: var(--ws-text-3);
  font-size: 0.875rem;
}

.kv dd {
  margin: 0;
  overflow-wrap: anywhere;
  font-size: 0.9375rem;
  font-weight: 500;
}

.link-btn {
  display: inline-flex;
  flex: none;
  align-items: center;
  gap: 0.5rem;
  height: 2.5rem;
  padding: 0 1rem;
  border: 1px solid var(--ws-border-strong);
  border-radius: var(--ws-radius-sm);
  background: var(--ws-surface-2);
  color: var(--ws-text);
  font-size: 0.875rem;
  font-weight: 600;
  text-decoration: none;
  cursor: pointer;
}

.link-btn:hover {
  background: var(--ws-surface-3);
}

.link-btn--danger {
  color: var(--ws-danger);
}

.soon {
  flex: none;
  padding: 0.3125rem 0.75rem;
  border-radius: 999px;
  background: var(--ws-surface-2);
  color: var(--ws-text-3);
  font-size: 0.75rem;
  font-weight: 700;
}

/* ----- Thanh lưu ----- */
.savebar {
  display: flex;
  align-items: center;
  justify-content: flex-end;
  gap: 0.75rem;
  margin-top: auto;
  padding-top: 1.25rem;
  border-top: 1px solid var(--ws-border);
}

.savebar__status {
  margin: 0 auto 0 0;
  color: var(--ws-text-2);
  font-size: 0.875rem;
}

.savebar__status.is-error {
  color: var(--ws-danger);
}

.sec-head {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 1rem;
  margin-bottom: 1rem;
}

.pw-form {
  display: flex;
  flex-direction: column;
  gap: 0.875rem;
}

.pw-grid {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: 0.875rem;
}

.pw-actions {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 0.75rem 1.25rem;
  margin-top: 0.25rem;
}

.sec-forgot {
  color: var(--ws-accent-text);
  font-size: 0.875rem;
  font-weight: 600;
  text-decoration: none;
}

.sec-forgot:hover {
  text-decoration: underline;
}

.pw-error {
  margin: 0.375rem 0 0;
  color: var(--ws-danger);
  font-size: 0.8125rem;
}

.pw-alert {
  margin: 0;
  padding: 0.75rem 1rem;
  border-radius: var(--ws-radius-sm);
  font-size: 0.875rem;
}

.pw-alert--error {
  border: 1px solid color-mix(in srgb, var(--ws-danger) 40%, transparent);
  background: color-mix(in srgb, var(--ws-danger) 12%, transparent);
  color: var(--ws-danger);
}

.pw-alert--success {
  border: 1px solid color-mix(in srgb, var(--ws-accent) 40%, transparent);
  background: var(--ws-accent-soft);
  color: var(--ws-text);
}

@media (max-width: 36rem) {
  .pw-grid {
    grid-template-columns: minmax(0, 1fr);
  }
}

@media (max-width: 64rem) {
  .settings {
    grid-template-columns: minmax(0, 1fr);
  }

  .settings__nav {
    padding: 0.5rem;
  }

  .settings__nav-title {
    display: none;
  }

  .settings__nav ul {
    flex-flow: row wrap;
  }

  .settings__tab {
    white-space: nowrap;
  }
}

@media (max-width: 36rem) {
  .themes {
    grid-template-columns: minmax(0, 1fr);
  }

  .row {
    flex-direction: column;
    align-items: flex-start;
    gap: 0.75rem;
  }

  .kv div {
    grid-template-columns: minmax(0, 1fr);
    gap: 0.125rem;
  }
}
</style>
