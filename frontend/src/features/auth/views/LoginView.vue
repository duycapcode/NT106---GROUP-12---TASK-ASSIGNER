<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import AppIcon from '@/shared/components/AppIcon.vue'
import BaseButton from '@/shared/components/BaseButton.vue'
import BaseCheckbox from '@/features/auth/components/BaseCheckbox.vue'
import FormAlert from '@/features/auth/components/FormAlert.vue'
import FormField from '@/features/auth/components/FormField.vue'
import { useAuth } from '@/features/auth/composables/useAuth'
import { useCountdown } from '@/features/auth/composables/useCountdown'
import { useForm } from '@/features/auth/composables/useForm'
import { initialUrlError } from '@/features/auth/services/supabaseAuthService'
import { getErrorMessage } from '@/features/auth/utils/errors'
import { safeRedirect } from '@/features/auth/utils/redirect'
import { required } from '@/features/auth/utils/validators'

interface LoginForm {
  username: string
  password: string
  remember: boolean
}

const STATUS_MESSAGES: Record<string, string> = {
  registered: 'Đã tạo tài khoản. Đăng nhập để bắt đầu.',
  'verify-email': 'Đã tạo tài khoản. Hãy kiểm tra hộp thư để xác nhận email trước khi đăng nhập.',
  'email-confirmed': 'Email đã được xác nhận. Bạn có thể đăng nhập ngay bây giờ.',
  'password-reset': 'Đã lưu mật khẩu mới. Đăng nhập bằng mật khẩu vừa đặt.',
}

const route = useRoute()
const router = useRouter()
const auth = useAuth()
const resendCooldown = useCountdown()

const initialEmail = typeof route.query.email === 'string' ? route.query.email : ''

const { values, errors, formError, submitting, touch, handleSubmit } = useForm<LoginForm>(
  { username: initialEmail, password: '', remember: true },
  {
    username: [required('Nhập địa chỉ email.')],
    password: [required('Nhập mật khẩu.')],
  },
)

const guestLoading = ref(false)
const resending = ref(false)
const resendNotice = ref('')
const statusMessage = computed(() => STATUS_MESSAGES[String(route.query.status ?? '')] ?? '')
const linkErrorMessage = computed(() =>
  initialUrlError ? 'Liên kết xác nhận email không hợp lệ hoặc đã hết hạn. Hãy yêu cầu gửi lại email.' : '',
)
const showResend = computed(() => {
  const emailText = values.username.trim()
  if (!emailText.includes('@')) return false
  if (route.query.status === 'verify-email' || !!initialUrlError) return true
  return formError.value.toLowerCase().includes('chưa được xác nhận')
})

watch(
  () => route.query.email,
  (next) => {
    if (typeof next === 'string' && next && !values.username) {
      values.username = next
    }
  },
)

const goToApp = () => router.replace(safeRedirect(route.query.redirect))

const onSubmit = handleSubmit(async (data) => {
  resendNotice.value = ''
  await auth.login(data)
  await goToApp()
})

async function onResendConfirmation(): Promise<void> {
  if (resending.value || resendCooldown.remaining.value > 0) return
  const targetEmail = values.username.trim()
  if (!targetEmail.includes('@')) {
    formError.value = 'Nhập địa chỉ email hợp lệ để gửi lại xác nhận.'
    return
  }
  resending.value = true
  formError.value = ''
  resendNotice.value = ''
  try {
    await auth.resendConfirmationEmail(targetEmail)
    resendNotice.value = `Đã gửi lại email xác nhận tới ${targetEmail}.`
    resendCooldown.start(60)
  } catch (error) {
    formError.value = getErrorMessage(error)
  } finally {
    resending.value = false
  }
}

async function onGuestLogin(): Promise<void> {
  guestLoading.value = true
  formError.value = ''
  try {
    await auth.loginAsGuest()
    await goToApp()
  } catch (error) {
    formError.value = getErrorMessage(error)
  } finally {
    guestLoading.value = false
  }
}
</script>

<template>
  <div class="auth-view">
    <header class="auth-header">
      <h1 class="auth-title">ĐĂNG NHẬP</h1>
      <p class="auth-subtitle">
        Chưa có tài khoản?&nbsp;
        <RouterLink :to="{ name: 'register' }" class="auth-link">Đăng kí ngay</RouterLink>
      </p>
      <FormAlert v-if="formError" tone="error">{{ formError }}</FormAlert>
      <FormAlert v-else-if="linkErrorMessage" tone="error">{{ linkErrorMessage }}</FormAlert>
      <FormAlert v-else-if="resendNotice" tone="success">{{ resendNotice }}</FormAlert>
      <FormAlert v-else-if="statusMessage" tone="success">{{ statusMessage }}</FormAlert>
      <div v-if="showResend" class="resend-row">
        <button
          type="button"
          class="auth-link resend-btn"
          :disabled="resending || resendCooldown.remaining.value > 0"
          @click="onResendConfirmation"
        >
          <template v-if="resending">Đang gửi lại email xác nhận…</template>
          <template v-else-if="resendCooldown.remaining.value > 0">
            Gửi lại email xác nhận ({{ resendCooldown.remaining.value }}s)
          </template>
          <template v-else>Gửi lại email xác nhận</template>
        </button>
      </div>
    </header>

    <form class="auth-form" novalidate @submit.prevent="onSubmit">
      <FormField
        v-model="values.username"
        label="Email"
        type="email"
        name="email"
        autocomplete="email"
        autocapitalize="off"
        spellcheck="false"
        :error="errors.username"
        @blur="touch('username')"
      />
      <FormField
        v-model="values.password"
        label="Mật khẩu"
        type="password"
        name="password"
        autocomplete="current-password"
        :error="errors.password"
        @blur="touch('password')"
      />

      <div class="auth-form__row">
        <BaseCheckbox v-model="values.remember">Ghi nhớ tôi</BaseCheckbox>
        <RouterLink :to="{ name: 'forgot-password' }" class="auth-link">Quên mật khẩu?</RouterLink>
      </div>

      <BaseButton type="submit" :loading="submitting" :disabled="guestLoading">ĐĂNG NHẬP</BaseButton>

      <BaseButton
        variant="secondary"
        class="guest-button"
        :loading="guestLoading"
        :disabled="submitting"
        @click="onGuestLogin"
      >
        <template #icon><AppIcon name="user-circle" :size="36" :stroke-width="1.6" /></template>
        Đăng nhập bằng Khách
      </BaseButton>
    </form>
  </div>
</template>

<style scoped>
.guest-button {
  margin-top: 0.25rem;
}

.resend-row {
  margin-top: 0.375rem;
}

.resend-btn {
  padding: 0;
  border: 0;
  background: none;
  font: inherit;
  font-size: 0.875rem;
  cursor: pointer;
}

.resend-btn:disabled {
  opacity: 0.6;
  cursor: default;
}
</style>
